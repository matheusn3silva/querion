using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Sql;

/// <summary>Criar, mudar e apagar tabelas, código e bancos no SQL Server.</summary>
[TestClass]
public sealed class StructureTests
{
    [TestMethod]
    [DataRow("CREATE TABLE dbo.Pedidos (Id int PRIMARY KEY, Cliente int REFERENCES Clientes (Id) ON DELETE CASCADE ON UPDATE SET NULL)", "CREATE TABLE dbo.Pedidos")]
    [DataRow("ALTER TABLE Pedidos ADD Nota int NOT NULL DEFAULT 0 CHECK (Nota >= 0)", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos ALTER COLUMN Nota bigint", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES b (a) ON DELETE SET NULL ON UPDATE CASCADE", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos DROP CONSTRAINT ck", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos WITH NOCHECK CHECK CONSTRAINT ALL", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos SET (LOCK_ESCALATION = AUTO)", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos DISABLE TRIGGER g", "ALTER TABLE Pedidos")]
    [DataRow("CREATE UNIQUE NONCLUSTERED INDEX ix ON Pedidos (Id) INCLUDE (a) WHERE a > 0", "CREATE UNIQUE NONCLUSTERED INDEX ix")]
    [DataRow("ALTER INDEX ALL ON Pedidos REBUILD", "ALTER INDEX ALL")]
    [DataRow("DROP INDEX ix ON Pedidos", "DROP INDEX ix")]
    [DataRow("DROP PROCEDURE IF EXISTS dbo.Fechar, [dbo].[Abrir caixa]", "DROP PROCEDURE dbo.Fechar, dbo.Abrir caixa")]
    [DataRow("DROP TRIGGER g ON DATABASE", "DROP TRIGGER g")]
    [DataRow("DISABLE TRIGGER g ON Pedidos", "DISABLE TRIGGER")]
    [DataRow("CREATE SCHEMA fiscal AUTHORIZATION dbo", "CREATE SCHEMA fiscal")]
    [DataRow("CREATE TYPE dbo.Lista AS TABLE (Id int)", "CREATE TYPE dbo.Lista")]
    [DataRow("CREATE SEQUENCE dbo.Numero START WITH 1", "CREATE SEQUENCE dbo.Numero")]
    [DataRow("CREATE LOGIN ana WITH PASSWORD = 'x', CHECK_POLICY = OFF", "CREATE LOGIN ana")]
    [DataRow("ALTER ROLE db_datareader DROP MEMBER ana", "ALTER ROLE db_datareader")]
    [DataRow("ALTER ROLE db_datareader ADD MEMBER ana", "ALTER ROLE db_datareader")]
    [DataRow("ALTER PARTITION FUNCTION f() MERGE RANGE (1)", "ALTER PARTITION FUNCTION f")]
    [DataRow("ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 4", "ALTER DATABASE SCOPED CONFIGURATION SET")]
    [DataRow("GRANT SELECT, INSERT, UPDATE (a), DELETE, EXECUTE ON dbo.Pedidos TO ana WITH GRANT OPTION", "GRANT")]
    [DataRow("DENY CREATE TABLE TO ana", "DENY")]
    [DataRow("REVOKE GRANT OPTION FOR SELECT ON Pedidos FROM ana CASCADE", "REVOKE")]
    [DataRow("UPDATE STATISTICS Pedidos", "UPDATE STATISTICS Pedidos")]
    [DataRow("SELECT * INTO dbo.Copia FROM Pedidos", "SELECT INTO dbo.Copia")]
    [DataRow("ALTER TABLE [dbo].[Itens]  WITH CHECK ADD  CONSTRAINT [fk] FOREIGN KEY([Cliente])\nREFERENCES [dbo].[Clientes] ([Id])", "ALTER TABLE dbo.Itens")]
    [DataRow("ALTER TABLE [dbo].[Itens] ADD  DEFAULT (getdate()) FOR [Criado]", "ALTER TABLE dbo.Itens")]
    [DataRow("CREATE TABLE [dbo].[a]([Id] [int] IDENTITY(1,1) NOT NULL, CONSTRAINT [PK] PRIMARY KEY CLUSTERED ([Id] ASC)WITH (PAD_INDEX = OFF, IGNORE_DUP_KEY = OFF) ON [PRIMARY]) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]", "CREATE TABLE dbo.a")]
    [DataRow("ALTER TABLE a REBUILD PARTITION = ALL WITH (DATA_COMPRESSION = PAGE)", "ALTER TABLE a")]
    [DataRow("CREATE SYNONYM dbo.s FOR filial.vendas.dbo.Pedidos", "CREATE SYNONYM dbo.s")]
    [DataRow("ALTER AUTHORIZATION ON SCHEMA::fiscal TO dbo", "ALTER AUTHORIZATION")]
    [DataRow("ALTER SCHEMA fiscal TRANSFER dbo.Notas", "ALTER SCHEMA fiscal")]
    [DataRow("ENABLE TRIGGER g ON Pedidos", "ENABLE TRIGGER")]
    public void Um_comando_de_estrutura_espera_a_confirmacao(string script, string described)
    {
        var plan = Plan(script);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.HasCount(1, SqlClassifier.Classify(script));
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.AreEqual(described, plan.DescribeStructure());
        Assert.IsTrue(plan.ChangesStructure && plan.IsAuthorized && plan.IsPredictable && plan.CanRunWithoutTransaction);

        // O servidor não conta um CREATE TABLE. "Zero linhas" não pode ser lido como "nada mudou".
        Assert.IsFalse(plan.CountsEveryRow);
        Assert.IsNull(plan.WordToType);
    }

    /// <summary>O texto de uma procedure ocupa o lote inteiro, e nada do que está nele roda agora.</summary>
    [TestMethod]
    [DataRow("CREATE PROCEDURE dbo.Fechar @Id int AS BEGIN UPDATE Pedidos SET a = 1 DELETE Itens COMMIT ROLLBACK EXEC x DROP DATABASE y END", "CREATE PROCEDURE dbo.Fechar")]
    [DataRow("create proc Fechar as delete Itens", "CREATE PROC Fechar")]
    [DataRow("ALTER PROCEDURE [dbo].[Fechar] WITH EXECUTE AS OWNER AS WHILE 1 = 1 BEGIN BEGIN TRAN COMMIT END", "ALTER PROCEDURE dbo.Fechar")]
    [DataRow("CREATE OR ALTER PROCEDURE dbo.Fechar AS SELECT 1", "CREATE OR ALTER PROCEDURE dbo.Fechar")]
    [DataRow("CREATE TRIGGER dbo.g ON Pedidos AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON UPDATE Itens SET a = 1 END", "CREATE TRIGGER dbo.g")]
    [DataRow("ALTER TRIGGER g ON Pedidos INSTEAD OF DELETE AS ROLLBACK", "ALTER TRIGGER g")]
    [DataRow("CREATE FUNCTION dbo.f (@x int) RETURNS TABLE AS RETURN (SELECT @x AS x)", "CREATE FUNCTION dbo.f")]
    [DataRow("ALTER FUNCTION dbo.f (@x int) RETURNS int AS BEGIN DECLARE @y int = 1; SET @y += 1; RETURN @y; END", "ALTER FUNCTION dbo.f")]
    [DataRow("CREATE VIEW dbo.v AS WITH x AS (SELECT 1 a) SELECT * FROM x", "CREATE VIEW dbo.v")]
    [DataRow("-- comentário\nCREATE PROCEDURE p AS SELECT 'DROP TABLE x'", "CREATE PROCEDURE p")]
    public void Criar_ou_alterar_codigo_espera_a_confirmacao(string script, string described)
    {
        foreach (var text in new[] { script, "SET ANSI_NULLS ON\nGO\nSET QUOTED_IDENTIFIER ON\nGO\n" + script + "\nGO\n" })
        {
            var plan = Plan(text);
            Assert.IsNull(plan.Problem, plan.Problem?.Title);
            Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
            Assert.AreEqual(described, plan.DescribeStructure());
            Assert.IsTrue(plan.IsAuthorized);
            Assert.AreEqual(0, plan.Commits);
        }
    }

    [TestMethod]
    [DataRow("DROP TABLE dbo.Pedidos", "DROP TABLE dbo.Pedidos")]
    [DataRow("DROP TABLE IF EXISTS a, dbo.[b c]", "DROP TABLE a, dbo.b c")]
    [DataRow("TRUNCATE TABLE Pedidos", "TRUNCATE TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos DROP COLUMN Nota", "ALTER TABLE Pedidos")]
    [DataRow("ALTER TABLE Pedidos DROP CONSTRAINT ck, COLUMN Nota", "ALTER TABLE Pedidos")]
    public void Apagar_dados_avisa_antes_e_ainda_espera_a_confirmacao(string script, string described)
    {
        var plan = Plan("SELECT 1\n" + script);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.AreEqual($"{described} 2", plan.Destructive.Select(s => $"{s.Text} {s.Line}").Single());
        Assert.IsFalse(plan.IsAuthorized);
        Assert.IsNull(plan.WordToType);
        plan.Authorize();
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("CREATE DATABASE Vendas", "CREATE DATABASE Vendas", null)]
    [DataRow("CREATE DATABASE Vendas ON PRIMARY (NAME = a, FILENAME = 'a.mdf') LOG ON (NAME = b, FILENAME = 'b.ldf') COLLATE Latin1_General_CI_AI", "CREATE DATABASE Vendas", null)]
    [DataRow("ALTER DATABASE Vendas SET SINGLE_USER WITH ROLLBACK IMMEDIATE", "ALTER DATABASE Vendas", null)]
    [DataRow("ALTER DATABASE [Vendas 2] MODIFY NAME = Vendas", "ALTER DATABASE Vendas 2", null)]
    [DataRow("DROP DATABASE Vendas", "DROP DATABASE Vendas", "Vendas")]
    [DataRow("DROP DATABASE IF EXISTS [Vendas 2]", "DROP DATABASE Vendas 2", "Vendas 2")]
    [DataRow("DROP DATABASE a, b", "DROP DATABASE a, b", "apagar")]
    [DataRow("BACKUP DATABASE Vendas TO DISK = 'v.bak' WITH INIT, COMPRESSION", "BACKUP DATABASE Vendas", null)]
    [DataRow("BACKUP LOG Vendas TO DISK = 'v.trn'", "BACKUP LOG Vendas", null)]
    [DataRow("RESTORE DATABASE Vendas FROM DISK = 'v.bak' WITH REPLACE, MOVE 'a' TO 'b'", "RESTORE DATABASE Vendas", "Vendas")]
    [DataRow("DBCC CHECKDB (Vendas) WITH NO_INFOMSGS", "DBCC CHECKDB", null)]
    [DataRow("KILL 52", "KILL", null)]
    [DataRow("ALTER RESOURCE GOVERNOR RECONFIGURE", "ALTER RESOURCE", null)]
    [DataRow("ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = dbo.f)", "ALTER RESOURCE", null)]
    [DataRow("CREATE FULLTEXT INDEX ON Pedidos (a) KEY INDEX pk", "CREATE FULLTEXT INDEX", null)]
    [DataRow("EXEC sp_configure 'show advanced options', 1", "EXEC sp_configure", null)]
    [DataRow("EXEC master.dbo.sp_detach_db 'Vendas'", "EXEC sp_detach_db", null)]
    [DataRow("RECONFIGURE WITH OVERRIDE", "RECONFIGURE WITH", null)]
    public void O_que_nao_tem_volta_exige_autorizacao(string script, string described, string? word)
    {
        var plan = Plan("USE master\nGO\n" + script);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
        Assert.AreEqual(described, plan.DescribeStructure());
        Assert.AreEqual(word, plan.WordToType);
        Assert.HasCount(1, plan.Permanent);
        Assert.IsFalse(plan.IsAuthorized || plan.CanRunWithoutTransaction);
        plan.Authorize();
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("ALTER DATABASE Vendas SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE Vendas")]
    [DataRow("IF DB_ID('Vendas') IS NOT NULL BEGIN ALTER DATABASE Vendas SET OFFLINE WITH ROLLBACK IMMEDIATE DROP DATABASE Vendas END")]
    [DataRow("EXEC sp_configure 'x', 1 RECONFIGURE")]
    [DataRow("DECLARE @c nvarchar(100) = 'v.bak' SET @c = @c + 'x' BACKUP DATABASE a TO DISK = @c BACKUP DATABASE b TO DISK = @c")]
    [DataRow("CREATE DATABASE Vendas\nGO\nALTER DATABASE Vendas SET RECOVERY SIMPLE\nGO\nSELECT name FROM sys.databases")]
    public void Varios_comandos_sem_volta_vao_juntos(string script)
    {
        var plan = Plan(script);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
        Assert.HasCount(2, plan.Permanent);
        StringAssert.EndsWith(plan.DescribeStructure(), " e mais 1 comando");
    }

    /// <summary>Junto com um comando sem volta, uma alteração seria gravada direto, sem a faixa de confirmação.</summary>
    [TestMethod]
    [DataRow("DROP DATABASE Vendas\nDELETE Pedidos WHERE Id = 1", "DROP DATABASE não pode ir junto com DELETE", 2)]
    [DataRow("DELETE Pedidos WHERE Id = 1\nGO\nBACKUP DATABASE x TO DISK = 'x'", "BACKUP DATABASE não pode ir junto com DELETE", 3)]
    [DataRow("KILL 52\nEXEC x", "KILL não pode ir junto com EXEC", 2)]
    [DataRow("BEGIN TRAN\nCREATE DATABASE x\nCOMMIT", "CREATE DATABASE não pode ir junto com BEGIN TRAN", 2)]
    [DataRow("CREATE DATABASE x\nGO\nUSE x\nGO\nCREATE TABLE a (b int)", "CREATE DATABASE não pode ir junto com CREATE TABLE", 5)]
    [DataRow("CREATE DATABASE x\nGO\nSET ROWCOUNT 1", "CREATE DATABASE não pode ir junto com SET", 3)]
    public void Comando_sem_volta_nao_se_mistura(string script, string title, int line)
    {
        var problem = Plan(script).Problem!;
        Assert.AreEqual(title, problem.Title);
        Assert.AreEqual(line, problem.Line);
    }

    /// <summary>DISABLE não é uma palavra reservada, então não dá para ter certeza. Na dúvida, nada roda sem transação.</summary>
    [TestMethod]
    [DataRow("KILL 52\nDISABLE TRIGGER g ON t")]
    [DataRow("DROP DATABASE x\nRECEIVE * FROM Fila")]
    public void Na_duvida_nao_roda_sem_transacao(string script)
    {
        var plan = Plan(script);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsFalse(plan.IsAuthorized || plan.CanRunWithoutTransaction);
    }

    /// <summary>O que vem depois de um comando de estrutura não pode se esconder dentro dele.</summary>
    [TestMethod]
    [DataRow("CREATE TABLE a (b int) DELETE Pedidos", nameof(SqlStatementKind.DataChange))]
    [DataRow("ALTER TABLE a ADD b int UPDATE Pedidos SET c = 1", nameof(SqlStatementKind.DataChange))]
    [DataRow("ALTER TABLE a ADD b int DROP TABLE Pedidos", nameof(SqlStatementKind.Structure))]
    [DataRow("ALTER TABLE a ALTER COLUMN b int ALTER TABLE a ADD c int", nameof(SqlStatementKind.Structure))]
    [DataRow("GRANT SELECT ON a TO b DELETE Pedidos", nameof(SqlStatementKind.DataChange))]
    [DataRow("GRANT SELECT ON a TO b COMMIT", nameof(SqlStatementKind.Transaction))]
    [DataRow("UPDATE STATISTICS a SET ROWCOUNT 5", nameof(SqlStatementKind.Unknown))]
    [DataRow("ALTER DATABASE x SET RECOVERY SIMPLE SET ROWCOUNT 5", nameof(SqlStatementKind.Unknown))]
    [DataRow("ALTER DATABASE x COLLATE y ROLLBACK", nameof(SqlStatementKind.Transaction))]
    [DataRow("DROP TABLE a EXEC b", nameof(SqlStatementKind.Execute))]
    [DataRow("SET @x = 1 DELETE Pedidos", nameof(SqlStatementKind.DataChange))]
    [DataRow("SET ANSI_NULLS ON DROP DATABASE a", nameof(SqlStatementKind.Permanent))]
    public void O_comando_seguinte_e_visto(string script, string second)
    {
        var statements = SqlClassifier.Classify(script);
        Assert.HasCount(2, statements);
        Assert.AreEqual(second, statements[1].Kind.ToString());
    }

    [TestMethod]
    [DataRow("DBCC SHOW_STATISTICS (Pedidos, pk)")]
    [DataRow("DBCC USEROPTIONS")]
    [DataRow("RESTORE HEADERONLY FROM DISK = 'v.bak' WITH FILE = 1")]
    [DataRow("SET @x = @x + (SELECT 1)")]
    public void So_leitura(string script)
    {
        var plan = Plan(script);
        Assert.AreEqual(ScriptMode.ReadOnly, plan.Mode);
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("CREATE TABLE x (a int) INSERT x VALUES (1)", "CREATE TABLE x e mais 1 comando")]
    [DataRow("INSERT y VALUES (1) CREATE TABLE x (a int) SELECT * FROM x UPDATE x SET a = 2 WHERE a = 1", "CREATE TABLE x e mais 2 comandos")]
    [DataRow("IF OBJECT_ID('p') IS NOT NULL DROP PROCEDURE p\nGO\nCREATE PROCEDURE p AS SELECT 1", "DROP PROCEDURE p e mais 1 comando")]
    public void Estrutura_e_dados_esperam_juntos(string script, string described)
    {
        var plan = Plan(script);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.AreEqual(described, plan.DescribeStructure());
    }

    [TestMethod]
    public void O_servidor_pode_exigir_que_rode_sem_transacao()
    {
        var plan = Plan("CREATE SERVER AUDIT a TO FILE (FILEPATH = 'x')");
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsTrue(plan.IsAuthorized && plan.CanRunWithoutTransaction);

        // Sem a transação, o aviso que não era preciso passa a ser.
        plan.TreatAsPermanent();
        Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
        Assert.IsFalse(plan.IsAuthorized || plan.CanRunWithoutTransaction);
        Assert.AreEqual("CREATE SERVER", plan.DescribeStructure());

        Assert.IsFalse(Plan("CREATE TABLE x (a int) INSERT x VALUES (1)").CanRunWithoutTransaction);
        Assert.IsFalse(Plan("DELETE x WHERE a = 1").CanRunWithoutTransaction);
    }

    [TestMethod]
    public void Desligar_o_servidor_continua_bloqueado() =>
        Assert.AreEqual("SHUTDOWN está bloqueado no Querion", Plan("SHUTDOWN WITH NOWAIT").Problem!.Title);

    [TestMethod]
    public void Diz_o_banco_certo()
    {
        Assert.AreEqual("Financeiro", Plan("DROP TABLE Financeiro.dbo.Contas").DescribeDatabases("Vendas"));
        Assert.AreEqual("Vendas e Financeiro", Plan("CREATE TABLE a (b int) CREATE TABLE Financeiro..a (b int)").DescribeDatabases("Vendas"));
        Assert.IsTrue(Plan("DROP DATABASE x").ChangesServer);
        Assert.IsFalse(Plan("DROP TABLE x").ChangesServer);
    }

    private static ScriptPlan Plan(string script) => TSqlDialect.Instance.CreatePlan(script, 1);
}

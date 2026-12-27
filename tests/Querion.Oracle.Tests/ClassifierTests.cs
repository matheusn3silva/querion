using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

[TestClass]
public sealed class ClassifierTests
{
    [TestMethod]
    [DataRow("SELECT * FROM pedidos")]
    [DataRow("select sysdate from dual")]
    [DataRow("(SELECT 1 FROM dual) UNION ALL (SELECT 2 FROM dual)")]
    [DataRow("WITH x AS (SELECT 1 AS n FROM dual) SELECT * FROM x")]
    [DataRow("WITH \"function\" AS (SELECT 1 AS n FROM dual) SELECT * FROM \"function\"")]
    [DataRow("SELECT 'DELETE FROM pedidos', q'[it's; COMMIT]', \"DELETE\" FROM t")]
    [DataRow("SELECT /*+ FULL(t) */ * FROM t FOR UPDATE")]
    [DataRow("SELECT LEVEL FROM dual CONNECT BY LEVEL <= 10")]
    public void Consulta(string sql) => Assert.AreEqual(SqlStatementKind.Select, Single(sql).Kind);

    [TestMethod]
    [DataRow("INSERT INTO vendas.pedidos VALUES (1)", "vendas.pedidos")]
    [DataRow("INSERT INTO t WITH x AS (SELECT 1 FROM dual) SELECT * FROM x", "t")]
    [DataRow("INSERT ALL INTO a VALUES (1) INTO b VALUES (2) SELECT 1 FROM dual", null)]
    [DataRow("INSERT FIRST WHEN 1 = 1 THEN INTO a VALUES (1) SELECT 1 FROM dual", null)]
    [DataRow("UPDATE pedidos p SET a = 1 WHERE id = 1", "pedidos")]
    [DataRow("UPDATE ONLY (pedidos) SET a = 1 WHERE id = 1", "pedidos")]
    [DataRow("UPDATE (SELECT a FROM t) SET a = 1 WHERE a = 2", null)]
    [DataRow("UPDATE \"Pedidos\" SET (a, b) = (SELECT 1, 2 FROM dual) WHERE id = 1", "Pedidos")]
    [DataRow("DELETE pedidos WHERE id = 1", "pedidos")]
    [DataRow("DELETE FROM pedidos@filial WHERE id = 1", "pedidos@filial")]
    [DataRow("DELETE /*+ x */ FROM vendas.pedidos WHERE id = 1", "vendas.pedidos")]
    [DataRow("MERGE INTO t USING s ON (t.id = s.id) WHEN MATCHED THEN UPDATE SET t.a = 1", "t")]
    public void Alteracao_com_alcance_definido(string sql, string? table)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.DataChange, statement.Kind);
        Assert.IsFalse(statement.MissingWhere);
        Assert.IsFalse(statement.HidesRows);
        Assert.AreEqual(table, statement.Name);
        Assert.AreEqual(table, Plan(sql).Table);
    }

    [TestMethod]
    [DataRow("DELETE FROM t")]
    [DataRow("DELETE t")]
    [DataRow("UPDATE t SET a = 1")]
    [DataRow("DELETE FROM t -- WHERE id = 1")]
    [DataRow("DELETE FROM t /* a /* b */ -- */ WHERE id = 1")]
    [DataRow("UPDATE t SET a = 'WHERE'")]
    [DataRow("UPDATE t SET a = q'[' WHERE ']'")]
    [DataRow("UPDATE t SET a = nq'! WHERE !'")]
    [DataRow("UPDATE t SET a = (SELECT b FROM u WHERE u.id = 1)")]
    [DataRow("DELETE FROM (SELECT * FROM t WHERE id = 1)")]
    [DataRow("UPDATE t SET \"WHERE\" = 1")]
    public void Sem_WHERE_e_percebido(string sql) => Assert.IsTrue(Single(sql).MissingWhere);

    /// <summary>No Oracle, um comando de estrutura também grava a alteração que esperava a confirmação.</summary>
    [TestMethod]
    [DataRow("COMMIT", "COMMIT")]
    [DataRow("commit work", "COMMIT")]
    [DataRow("/* x */ COMMIT WRITE NOWAIT", "COMMIT")]
    [DataRow("ROLLBACK", "ROLLBACK")]
    [DataRow("ROLLBACK TO x", "ROLLBACK")]
    [DataRow("SAVEPOINT x", "SAVEPOINT")]
    [DataRow("SET TRANSACTION READ WRITE", "SET TRANSACTION")]
    [DataRow("SET CONSTRAINTS ALL DEFERRED", "SET CONSTRAINTS")]
    [DataRow("CREATE TABLE x (a NUMBER)", "CREATE TABLE")]
    [DataRow("CREATE GLOBAL TEMPORARY TABLE x (a NUMBER)", "CREATE GLOBAL")]
    [DataRow("CREATE TABLE x AS SELECT * FROM t", "CREATE TABLE")]
    [DataRow("CREATE OR REPLACE PROCEDURE p IS BEGIN DELETE FROM t; END;", "CREATE OR")]
    [DataRow("ALTER TABLE x ADD b NUMBER", "ALTER TABLE")]
    [DataRow("ALTER SYSTEM FLUSH SHARED_POOL", "ALTER SYSTEM")]
    [DataRow("DROP TABLE x", "DROP TABLE")]
    [DataRow("TRUNCATE TABLE x", "TRUNCATE TABLE")]
    [DataRow("FLASHBACK TABLE x TO BEFORE DROP", "FLASHBACK TABLE")]
    [DataRow("PURGE RECYCLEBIN", "PURGE")]
    [DataRow("RENAME a TO b", "RENAME")]
    [DataRow("COMMENT ON TABLE x IS 'y'", "COMMENT")]
    [DataRow("ANALYZE TABLE x COMPUTE STATISTICS", "ANALYZE")]
    [DataRow("AUDIT ALL", "AUDIT")]
    [DataRow("GRANT ALL ON x TO y", "GRANT")]
    [DataRow("REVOKE ALL ON x FROM y", "REVOKE")]
    public void Transacao_e_estrutura_sao_bloqueadas(string sql, string command)
    {
        foreach (var script in new[] { sql, "SELECT 1 FROM dual; " + sql, "UPDATE t SET a = 1 WHERE id = 1;\n" + sql + ";", "BEGIN x; END;\n/\n" + sql })
        {
            var plan = Plan(script);
            Assert.IsNotNull(plan.Problem, script);
            StringAssert.StartsWith(plan.Problem.Title, command + " está bloqueado");
        }
    }

    [TestMethod]
    [DataRow("BEGIN fecha; END;", "BEGIN")]
    [DataRow("DECLARE x NUMBER; BEGIN DELETE FROM t; END;", "DECLARE")]
    [DataRow("<<inicio>> BEGIN fecha; END;", "BEGIN")]
    [DataRow("CALL fecha()", "CALL")]
    [DataRow("BEGIN SAVEPOINT a; ROLLBACK TO a; END;", "BEGIN")]
    [DataRow("BEGIN pacote.commit; x := 'COMMIT;'; END;", "BEGIN")]
    [DataRow("WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual", "WITH FUNCTION")]
    public void Codigo_chamado_pede_autorizacao(string sql, string command)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.Execute, statement.Kind);
        Assert.AreEqual(command, statement.Command);

        var plan = Plan(sql);
        Assert.IsNull(plan.Problem);
        Assert.HasCount(1, plan.Batches);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsFalse(plan.IsAuthorized);
        Assert.IsTrue(plan.MayCommitAlone);
    }

    [TestMethod]
    [DataRow("BEGIN\n DELETE FROM t;\n COMMIT;\nEND;", "COMMIT", 3)]
    [DataRow("DECLARE x NUMBER;\nBEGIN\n IF x = 1 THEN ROLLBACK; END IF; END;", "ROLLBACK", 3)]
    [DataRow("BEGIN COMMIT WORK; END;", "COMMIT", 1)]
    [DataRow("BEGIN dbms_transaction.commit; END;", "COMMIT", 1)]
    [DataRow("BEGIN dbms_utility.exec_ddl_statement(comando); END;", "EXEC_DDL_STATEMENT", 1)]
    [DataRow("BEGIN\n  EXECUTE IMMEDIATE 'commit';\nEND;", "COMMIT", 2)]
    [DataRow("BEGIN EXECUTE IMMEDIATE ('ROLLBACK'); END;", "ROLLBACK", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE q'[ COMMIT ]'; END;", "COMMIT", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE nq'!commit!'; END;", "COMMIT", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE '/* x */ COMMIT WORK'; END;", "COMMIT", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE 'BEGIN UPDATE t SET a = ''x''; COMMIT; END;'; END;", "COMMIT", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE 'BEGIN EXECUTE IMMEDIATE ''COMMIT''; END;'; END;", "COMMIT", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE 'TRUNCATE TABLE ' || nome; END;", "TRUNCATE TABLE", 1)]
    [DataRow("BEGIN EXECUTE IMMEDIATE 'DROP TABLE t'; END;", "DROP TABLE", 1)]
    [DataRow("DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN DELETE FROM t; COMMIT; END;", "COMMIT", 1)]
    [DataRow("WITH FUNCTION f RETURN NUMBER IS BEGIN COMMIT; RETURN 1; END; SELECT f FROM dual", "COMMIT", 1)]
    public void COMMIT_dentro_de_um_bloco_e_bloqueado(string sql, string command, int line)
    {
        var problem = Plan(sql).Problem;
        Assert.AreEqual($"{command} está bloqueado no Querion", problem!.Title);
        Assert.AreEqual(line, problem.Line);
    }

    [TestMethod]
    [DataRow("alter session set nls_date_format = 'DD/MM/YYYY'", "ALTER SESSION SET NLS_DATE_FORMAT")]
    public void Ajuste_da_conexao_dispensa_aviso(string sql, string setting)
    {
        var plan = Plan(sql + "; SELECT * FROM pedidos");
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.ReadOnly, plan.Mode);
        Assert.IsTrue(plan.IsAuthorized && plan.ChangesDatabase);
        Assert.AreEqual(setting, plan.SessionSettings.Single());
    }

    /// <summary>O esquema volta sozinho quando a conexão cai, então não é um ajuste que se perde.</summary>
    [TestMethod]
    [DataRow("UPDATE pedidos SET a = 1 WHERE id = 1", "ATUAL")]
    [DataRow("UPDATE vendas.pedidos SET a = 1 WHERE id = 1", "VENDAS")]
    [DataRow("UPDATE \"Vendas\".pedidos SET a = 1 WHERE id = 1", "Vendas")]
    [DataRow("DELETE FROM pedidos@filial WHERE id = 1", "link FILIAL")]
    [DataRow("DELETE FROM vendas.pedidos@filial.exemplo WHERE id = 1", "link FILIAL.EXEMPLO")]
    [DataRow("DELETE FROM pedidos WHERE id = 1; DELETE FROM vendas.pedidos WHERE id = 1", "ATUAL e VENDAS")]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = vendas; DELETE FROM pedidos WHERE id = 1", "VENDAS")]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = \"Vendas\"; DELETE FROM pedidos WHERE id = 1", "Vendas")]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = vendas; BEGIN fecha_mes; END;", "VENDAS")]
    public void Confirmacao_diz_o_esquema_certo(string sql, string place)
    {
        var plan = Plan(sql);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(place, plan.DescribeDatabases("ATUAL"));
        Assert.IsEmpty(plan.SessionSettings);
        Assert.AreEqual(sql.StartsWith("ALTER"), plan.ChangesDatabase);
    }

    [TestMethod]
    [DataRow("ALTER SESSION ENABLE COMMIT IN PROCEDURE")]
    [DataRow("ALTER SESSION SET NLS_DATE_FORMAT = 'x' CURRENT_SCHEMA = y")]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = y ENABLE COMMIT IN PROCEDURE")]
    [DataRow("ALTER SESSION SET ISOLATION_LEVEL = SERIALIZABLE")]
    [DataRow("ALTER SESSION SET CONTAINER = x")]
    [DataRow("ALTER SESSION")]
    public void Outros_ajustes_da_conexao_sao_bloqueados(string sql) =>
        Assert.AreEqual("Esta opção do ALTER SESSION está bloqueada no Querion", Plan(sql).Problem!.Title);

    [TestMethod]
    [DataRow("EXPLAIN PLAN FOR SELECT 1 FROM dual")]
    [DataRow("LOCK TABLE t IN EXCLUSIVE MODE")]
    [DataRow("SET ROLE x")]
    [DataRow("\"SELECT\" 1")]
    [DataRow("1")]
    [DataRow("SELECT 'sem fim")]
    [DataRow("SELECT q'[sem fim]")]
    [DataRow("SELECT 1 /* sem fim")]
    [DataRow("SELECT 1\0")]
    [DataRow("DELETE FROM t -- x\rWHERE id = 1")]
    [DataRow("COMMIT\u00A0")]
    [DataRow("(")]
    public void O_resto_e_tratado_como_perigoso(string sql)
    {
        Assert.AreEqual(SqlStatementKind.Unknown, Single(sql).Kind);
        var plan = Plan(sql);
        Assert.IsNull(plan.Problem);
        Assert.IsFalse(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("SET SERVEROUTPUT ON\nBEGIN x; END;\n/", "SET")]
    [DataRow("DESC pedidos", "DESC")]
    [DataRow("show errors", "SHOW")]
    [DataRow("@script.sql", "@")]
    [DataRow("SELECT 1 FROM dual;\nEXEC fecha", "EXEC")]
    public void Comando_do_SQLPlus_e_explicado(string script, string command) =>
        Assert.AreEqual($"{command} só existe no SQL*Plus e no SQL Developer", Plan(script).Problem!.Title);

    [TestMethod]
    public void O_modo_depende_do_que_o_script_faz()
    {
        Assert.AreEqual(ScriptMode.ReadOnly, Plan("SELECT 1 FROM dual; SELECT 2 FROM dual").Mode);
        var change = Plan("SELECT 1 FROM dual; UPDATE t SET a = 1 WHERE id = 1");
        Assert.AreEqual(ScriptMode.Transaction, change.Mode);
        Assert.IsTrue(change.IsAuthorized && change.IsPredictable && change.CountsEveryRow);
        Assert.IsFalse(Plan("DELETE FROM t").IsAuthorized);
    }

    private static ScriptPlan Plan(string script) => OracleDialect.Instance.CreatePlan(script, 1);

    /// <summary>O primeiro comando. Um bloco com COMMIT tem outros.</summary>
    private static SqlStatement Single(string sql) => OracleClassifier.Classify(sql).Single();
}

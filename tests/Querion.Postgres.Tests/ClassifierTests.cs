using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

[TestClass]
public sealed class ClassifierTests
{
    [TestMethod]
    [DataRow("SELECT * FROM pedidos")]
    [DataRow("select 1 as into, t.into from t")]
    [DataRow("(SELECT 1) UNION ALL (SELECT 2)")]
    [DataRow("((SELECT 1))")]
    [DataRow("VALUES (1), (2)")]
    [DataRow("TABLE pedidos")]
    [DataRow("SHOW search_path")]
    [DataRow("EXPLAIN SELECT 1")]
    [DataRow("WITH x AS (SELECT 1) SELECT * FROM x")]
    [DataRow("WITH RECURSIVE x (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM x), y AS NOT MATERIALIZED (SELECT 2) SELECT * FROM x, y")]
    [DataRow("WITH \"update\" AS MATERIALIZED (SELECT 1) SELECT * FROM \"update\"")]
    [DataRow("SELECT 'DELETE FROM pedidos', $$ DROP TABLE x $$, \"delete\", update FROM t")]
    [DataRow("SELECT * FROM t FOR UPDATE")]
    public void Consulta(string sql) => Assert.AreEqual(SqlStatementKind.Select, Single(sql).Kind);

    [TestMethod]
    [DataRow("INSERT INTO vendas.pedidos VALUES (1)", "vendas.pedidos")]
    [DataRow("INSERT INTO t (a) SELECT 1 ON CONFLICT (a) DO UPDATE SET a = 2 RETURNING *", "t")]
    [DataRow("UPDATE ONLY pedidos p SET a = 1 WHERE id = 1", "pedidos")]
    [DataRow("UPDATE \"Pedidos\" SET a = 1 FROM u WHERE id = 1", "Pedidos")]
    [DataRow("DELETE FROM ONLY (pedidos) WHERE id = 1", "pedidos")]
    [DataRow("DELETE FROM vendas.\"Itens do \"\"Pedido\"\"\" WHERE id = 1", "vendas.Itens do \"Pedido\"")]
    [DataRow("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN DELETE", "t")]
    [DataRow("WITH x AS (SELECT 1 AS id) DELETE FROM t WHERE id IN (SELECT id FROM x)", "t")]
    public void Alteracao_com_alcance_definido(string sql, string table)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.DataChange, statement.Kind);
        Assert.IsFalse(statement.MissingWhere);
        Assert.IsFalse(statement.HidesRows);
        Assert.AreEqual(table, statement.Name);
    }

    [TestMethod]
    [DataRow("DELETE FROM t")]
    [DataRow("UPDATE t SET a = 1")]
    [DataRow("DELETE FROM t -- WHERE id = 1")]
    [DataRow("UPDATE t SET a = 'WHERE'")]
    [DataRow("UPDATE t SET a = $$ WHERE $$")]
    [DataRow("UPDATE t SET a = (SELECT b FROM u WHERE u.id = 1)")]
    [DataRow("DELETE FROM t USING u")]
    [DataRow("UPDATE t SET a = 1 RETURNING 1 AS where")]
    [DataRow("UPDATE t SET a = u.where FROM u")]
    [DataRow("WITH x AS (SELECT 1 WHERE true) DELETE FROM t")]
    public void Sem_WHERE_e_percebido(string sql) => Assert.IsTrue(Single(sql).MissingWhere);

    /// <summary>O servidor só conta as linhas do comando principal.</summary>
    [TestMethod]
    public void Alteracao_dentro_do_WITH_nao_passa_despercebida()
    {
        var statements = PostgresClassifier.Classify(
            "WITH a AS (DELETE FROM x RETURNING *), b AS (WITH c AS (SELECT 1) UPDATE y SET v = 1 WHERE id = 1 RETURNING *) SELECT * FROM a, b");
        Assert.AreEqual("DELETE x, UPDATE y, SELECT ", string.Join(", ", statements.Select(s => $"{s.Command} {s.Name}")));
        Assert.IsTrue(statements[0].MissingWhere);
        Assert.IsFalse(statements[1].MissingWhere);
        Assert.IsTrue(statements[0].HidesRows && statements[1].HidesRows);

        var plan = PostgresDialect.Instance.CreatePlan("WITH a AS (DELETE FROM x WHERE id = 1 RETURNING *) INSERT INTO y SELECT * FROM a", 1);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsTrue(plan.IsPredictable);
        Assert.IsFalse(plan.CountsEveryRow);
        Assert.IsNull(plan.Table);
    }

    [TestMethod]
    [DataRow("BEGIN", "BEGIN")]
    [DataRow("start transaction read write", "START TRANSACTION")]
    [DataRow("COMMIT", "COMMIT")]
    [DataRow("/* x */ COMMIT AND CHAIN", "COMMIT")]
    [DataRow("COMMIT PREPARED 'x'", "COMMIT")]
    [DataRow("END", "END")]
    [DataRow("ROLLBACK TO x", "ROLLBACK")]
    [DataRow("ABORT", "ABORT")]
    [DataRow("SAVEPOINT x", "SAVEPOINT")]
    [DataRow("RELEASE x", "RELEASE")]
    [DataRow("PREPARE TRANSACTION 'x'", "PREPARE TRANSACTION")]
    [DataRow("SET TRANSACTION READ WRITE", "SET TRANSACTION")]
    [DataRow("SET LOCAL TRANSACTION READ WRITE", "SET TRANSACTION")]
    [DataRow("SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE", "SET TRANSACTION")]
    [DataRow("CREATE TABLE x (a int)", "CREATE TABLE")]
    [DataRow("CREATE TEMP TABLE x (a int)", "CREATE TEMP")]
    [DataRow("ALTER TABLE x ADD b int", "ALTER TABLE")]
    [DataRow("DROP TABLE x", "DROP TABLE")]
    [DataRow("TRUNCATE x", "TRUNCATE X")]
    [DataRow("GRANT ALL ON x TO y", "GRANT")]
    [DataRow("VACUUM", "VACUUM")]
    [DataRow("SELECT * INTO x FROM t", "SELECT INTO")]
    [DataRow("WITH a AS (SELECT 1) SELECT * INTO TEMP x FROM a", "SELECT INTO")]
    [DataRow("COPY t TO PROGRAM 'x'", "COPY")]
    [DataRow("COPY (SELECT 1) TO STDOUT", "COPY")]
    public void Transacao_e_estrutura_sao_bloqueadas(string sql, string command)
    {
        foreach (var script in new[] { sql, "SELECT 1; " + sql, "UPDATE t SET a = 1 WHERE id = 1;\n" + sql + ";" })
        {
            var plan = PostgresDialect.Instance.CreatePlan(script, 1);
            Assert.IsNotNull(plan.Problem, script);
            StringAssert.StartsWith(plan.Problem.Title, command + " está bloqueado");
        }
    }

    [TestMethod]
    [DataRow("CALL fecha()")]
    [DataRow("DO $$ BEGIN END $$")]
    [DataRow("EXECUTE x")]
    public void Codigo_chamado(string sql) => Assert.AreEqual(SqlStatementKind.Execute, Single(sql).Kind);

    [TestMethod]
    [DataRow("SET search_path TO vendas")]
    [DataRow("SET SESSION search_path = vendas, public")]
    public void Escolha_do_esquema_dispensa_aviso(string sql) => Assert.AreEqual(SqlStatementKind.Setup, Single(sql).Kind);

    [TestMethod]
    [DataRow("SET LOCAL search_path = vendas")]
    [DataRow("SET role x")]
    [DataRow("SET transaction_read_only = off")]
    [DataRow("PREPARE x AS DELETE FROM t")]
    [DataRow("LOCK t")]
    [DataRow("NOTIFY x")]
    [DataRow("DISCARD ALL")]
    [DataRow("\"SELECT\" 1")]
    [DataRow("1")]
    [DataRow("SELECT 'sem fim")]
    [DataRow("SELECT 1\0")]
    [DataRow("WITH x SELECT 1")]
    [DataRow("WITH x AS (SELECT 1")]
    [DataRow("WITH x AS () SELECT 1")]
    [DataRow("WITH")]
    [DataRow("(")]
    public void O_resto_e_tratado_como_perigoso(string sql) => Assert.AreEqual(SqlStatementKind.Unknown, Single(sql).Kind);

    [TestMethod]
    public void O_modo_depende_do_que_o_script_faz()
    {
        Assert.AreEqual(ScriptMode.ReadOnly, Plan("SELECT 1; SHOW all").Mode);
        var path = Plan("SET search_path TO vendas; SELECT * FROM pedidos");
        Assert.AreEqual(ScriptMode.ReadOnly, path.Mode);
        Assert.IsTrue(path.ChangesDatabase);
        Assert.IsTrue(path.IsAuthorized);

        var change = Plan("SELECT 1; UPDATE t SET a = 1 WHERE id = 1");
        Assert.AreEqual(ScriptMode.Transaction, change.Mode);
        Assert.IsTrue(change.IsAuthorized);
        Assert.IsTrue(change.CountsEveryRow);
        Assert.IsFalse(Plan("DELETE FROM t").IsAuthorized);

        // No PostgreSQL, o código chamado não consegue gravar antes da confirmação.
        var call = Plan("CALL fecha()");
        Assert.IsFalse(call.IsAuthorized);
        Assert.IsFalse(call.IsPredictable);
        Assert.IsFalse(call.MayCommitAlone);
        Assert.AreEqual("Os comandos do psql não funcionam aqui", Plan(@"\d pedidos").Problem!.Title);
    }

    private static ScriptPlan Plan(string script) => PostgresDialect.Instance.CreatePlan(script, 1);

    private static SqlStatement Single(string sql) => PostgresClassifier.Classify(sql).Single();
}

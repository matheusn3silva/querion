using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

/// <summary>Criar, mudar e apagar tabelas, código e bancos no PostgreSQL.</summary>
[TestClass]
public sealed class StructureTests
{
    [TestMethod]
    [DataRow("CREATE TABLE IF NOT EXISTS vendas.pedidos (id int REFERENCES c (id) ON DELETE CASCADE)", "CREATE TABLE vendas.pedidos")]
    [DataRow("CREATE UNLOGGED TABLE x AS SELECT 1", "CREATE UNLOGGED TABLE x")]
    [DataRow("ALTER TABLE ONLY pedidos ADD COLUMN nota int NOT NULL DEFAULT 0", "ALTER TABLE pedidos")]
    [DataRow("ALTER TABLE pedidos ALTER COLUMN nota DROP DEFAULT, ALTER nota DROP NOT NULL, DROP CONSTRAINT ck", "ALTER TABLE pedidos")]
    [DataRow("CREATE UNIQUE INDEX ix ON pedidos (id)", "CREATE UNIQUE INDEX ix")]
    [DataRow("CREATE INDEX ON pedidos (id)", "CREATE INDEX")]
    [DataRow("DROP INDEX ix", "DROP INDEX ix")]
    [DataRow("CREATE SCHEMA vendas", "CREATE SCHEMA vendas")]
    [DataRow("CREATE EXTENSION IF NOT EXISTS pgcrypto", "CREATE EXTENSION pgcrypto")]
    [DataRow("ALTER TYPE cor ADD VALUE 'azul'", "ALTER TYPE cor")]
    [DataRow("CREATE ROLE ana LOGIN PASSWORD 'x'", "CREATE ROLE ana")]
    [DataRow("ALTER DATABASE vendas RENAME TO antigas", "ALTER DATABASE vendas")]
    [DataRow("ALTER DATABASE vendas SET work_mem = '64MB'", "ALTER DATABASE vendas")]
    [DataRow("ALTER DEFAULT PRIVILEGES IN SCHEMA x GRANT SELECT ON TABLES TO ana", "ALTER DEFAULT PRIVILEGES")]
    [DataRow("GRANT SELECT, DELETE ON pedidos TO ana", "GRANT")]
    [DataRow("REVOKE ALL ON SCHEMA x FROM ana", "REVOKE")]
    [DataRow("COMMENT ON TABLE pedidos IS 'x'", "COMMENT")]
    [DataRow("REFRESH MATERIALIZED VIEW CONCURRENTLY resumo", "REFRESH MATERIALIZED VIEW resumo")]
    [DataRow("REINDEX TABLE pedidos", "REINDEX TABLE pedidos")]
    [DataRow("ANALYZE pedidos", "ANALYZE pedidos")]
    [DataRow("CLUSTER pedidos USING pk", "CLUSTER pedidos")]
    [DataRow("SELECT * INTO copia FROM pedidos", "SELECT INTO copia")]
    [DataRow("WITH a AS (SELECT 1) SELECT * INTO UNLOGGED TABLE v.copia FROM a", "SELECT INTO v.copia")]
    [DataRow("CREATE VIEW v AS SELECT 1", "CREATE VIEW v")]
    [DataRow("CREATE OR REPLACE FUNCTION vendas.fecha(id int) RETURNS void LANGUAGE plpgsql AS $$ BEGIN DELETE FROM t; COMMIT; END $$", "CREATE OR REPLACE FUNCTION vendas.fecha")]
    [DataRow("CREATE OR REPLACE PROCEDURE fecha() LANGUAGE sql AS 'DELETE FROM t; DROP TABLE x;'", "CREATE OR REPLACE PROCEDURE fecha")]
    [DataRow("CREATE PROCEDURE fecha() BEGIN ATOMIC DELETE FROM t; UPDATE t SET a = CASE WHEN a = 1 THEN 2 END; END", "CREATE PROCEDURE fecha")]
    [DataRow("CREATE TRIGGER g BEFORE INSERT OR UPDATE OR DELETE ON t FOR EACH ROW EXECUTE PROCEDURE f()", "CREATE TRIGGER g")]
    [DataRow("CREATE CONSTRAINT TRIGGER g AFTER INSERT ON t FOR EACH ROW EXECUTE FUNCTION f()", "CREATE CONSTRAINT TRIGGER g")]
    [DataRow("DROP TRIGGER IF EXISTS g ON t", "DROP TRIGGER g")]
    [DataRow("ALTER FUNCTION fecha(int) OWNER TO ana", "ALTER FUNCTION fecha")]
    [DataRow("CREATE RULE r AS ON INSERT TO t DO ALSO (INSERT INTO a VALUES (1); DELETE FROM b)", "CREATE RULE r")]
    public void Estrutura_espera_a_confirmacao(string script, string described)
    {
        foreach (var text in new[] { script, "SELECT 1; " + script + ";" })
        {
            var plan = Plan(text);
            Assert.IsNull(plan.Problem, plan.Problem?.Title);
            Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
            Assert.AreEqual(described, plan.DescribeStructure());
            Assert.IsTrue(plan.IsAuthorized && plan.IsPredictable && plan.CanRunWithoutTransaction);
            Assert.IsFalse(plan.CountsEveryRow || plan.UsesTemporary);
        }
    }

    [TestMethod]
    [DataRow("DROP TABLE vendas.pedidos, itens CASCADE", "DROP TABLE vendas.pedidos, itens")]
    [DataRow("DROP SCHEMA IF EXISTS vendas", "DROP SCHEMA vendas")]
    [DataRow("DROP TYPE cor CASCADE", "DROP TYPE cor")]
    [DataRow("DROP OWNED BY ana", "DROP OWNED")]
    [DataRow("TRUNCATE pedidos", "TRUNCATE pedidos")]
    [DataRow("TRUNCATE TABLE ONLY vendas.pedidos RESTART IDENTITY", "TRUNCATE TABLE vendas.pedidos")]
    [DataRow("ALTER TABLE pedidos DROP COLUMN nota", "ALTER TABLE pedidos")]
    [DataRow("ALTER TABLE vendas.pedidos DROP nota", "ALTER TABLE vendas.pedidos")]
    [DataRow("ALTER TABLE pedidos ADD a int, DROP IF EXISTS nota", "ALTER TABLE pedidos")]
    public void Apagar_dados_avisa_antes_e_ainda_espera_a_confirmacao(string script, string described)
    {
        var plan = Plan(script);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.AreEqual(described, plan.Destructive.Single().Text);
        Assert.IsFalse(plan.IsAuthorized);
        Assert.IsNull(plan.WordToType);
    }

    [TestMethod]
    [DataRow("CREATE DATABASE vendas ENCODING 'UTF8'", "CREATE DATABASE vendas", null)]
    [DataRow("DROP DATABASE IF EXISTS vendas", "DROP DATABASE vendas", "vendas")]
    [DataRow("DROP DATABASE \"Vendas 2\"", "DROP DATABASE Vendas 2", "Vendas 2")]
    [DataRow("ALTER DATABASE vendas SET TABLESPACE rapido", "ALTER DATABASE vendas", null)]
    [DataRow("CREATE TABLESPACE rapido LOCATION '/x'", "CREATE TABLESPACE rapido", null)]
    [DataRow("ALTER SYSTEM SET work_mem = '1MB'", "ALTER SYSTEM", null)]
    [DataRow("VACUUM", "VACUUM", null)]
    [DataRow("VACUUM FULL VERBOSE pedidos", "VACUUM pedidos", null)]
    [DataRow("VACUUM (ANALYZE) pedidos", "VACUUM", null)]
    [DataRow("CREATE INDEX CONCURRENTLY IF NOT EXISTS ix ON t (a)", "CREATE INDEX ix", null)]
    [DataRow("DROP INDEX CONCURRENTLY ix", "DROP INDEX ix", null)]
    [DataRow("REINDEX DATABASE vendas", "REINDEX DATABASE vendas", null)]
    public void O_que_nao_tem_volta_exige_autorizacao(string script, string described, string? word)
    {
        var plan = Plan("SET search_path TO x; SELECT 1; " + script);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
        Assert.AreEqual(described, plan.DescribeStructure());
        Assert.AreEqual(word, plan.WordToType);
        Assert.IsFalse(plan.IsAuthorized || plan.CanRunWithoutTransaction);
    }

    [TestMethod]
    [DataRow("DROP DATABASE x;\nDELETE FROM t WHERE id = 1", "DROP DATABASE não pode ir junto com DELETE")]
    [DataRow("CREATE TABLE a (b int);\nVACUUM", "VACUUM não pode ir junto com CREATE TABLE")]
    [DataRow("VACUUM;\nCALL fecha()", "VACUUM não pode ir junto com CALL")]
    public void Comando_sem_volta_nao_se_mistura(string script, string title)
    {
        var problem = Plan(script).Problem!;
        Assert.AreEqual(title, problem.Title);
        Assert.AreEqual(2, problem.Line);
    }

    /// <summary>Se a conexão cair, a tabela some, e o mesmo nome passa a ser o de uma tabela de verdade.</summary>
    [TestMethod]
    [DataRow("CREATE TEMP TABLE pedidos (a int)", "CREATE TEMP TABLE")]
    [DataRow("CREATE LOCAL TEMPORARY TABLE pedidos AS SELECT 1", "CREATE LOCAL TEMPORARY TABLE")]
    [DataRow("SELECT * INTO TEMP pedidos FROM t", "SELECT INTO")]
    public void Tabela_temporaria_e_lembrada(string script, string setting)
    {
        var plan = Plan(script);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsTrue(plan.UsesTemporary);
        Assert.AreEqual(setting, plan.SessionSettings.Single());
    }

    /// <summary>Um ponto e vírgula dentro do código não termina o comando. É a mesma conta do psql.</summary>
    [TestMethod]
    [DataRow("CREATE FUNCTION f() RETURNS int BEGIN ATOMIC SELECT 1; SELECT CASE WHEN true THEN 1 ELSE 2 END; END; SELECT 2", 2)]
    [DataRow("CREATE OR REPLACE PROCEDURE p() BEGIN ATOMIC DELETE FROM t; END; CREATE TABLE b (c int); SELECT 1", 3)]
    [DataRow("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS $$ SELECT 1; SELECT 2; $$; SELECT 2", 2)]
    [DataRow("CREATE RULE r AS ON INSERT TO t DO ALSO (DELETE FROM a; DELETE FROM b); SELECT 1", 2)]
    [DataRow("CREATE TABLE begin_case (a int); SELECT 1", 2)]
    [DataRow("CREATE TRIGGER g BEFORE INSERT ON t EXECUTE FUNCTION f(); SELECT 1", 2)]
    [DataRow("CREATE FUNCTION f(a int DEFAULT (1)) RETURNS int RETURN a; SELECT 1", 2)]
    [DataRow("SELECT CASE WHEN true THEN 1 END; SELECT 1", 2)]
    [DataRow("SELECT (1; SELECT 1", 2)]
    public void Separa_os_comandos(string script, int count) => Assert.HasCount(count, PostgresDialect.Instance.Split(script));

    private static ScriptPlan Plan(string script) => PostgresDialect.Instance.CreatePlan(script, 1);
}

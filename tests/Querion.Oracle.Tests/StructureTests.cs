using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

/// <summary>Criar, mudar e apagar tabelas, código e usuários no Oracle, onde nada disso tem volta.</summary>
[TestClass]
public sealed class StructureTests
{
    [TestMethod]
    [DataRow("CREATE TABLE vendas.pedidos (id NUMBER)", "CREATE TABLE vendas.pedidos")]
    [DataRow("CREATE GLOBAL TEMPORARY TABLE x (a NUMBER) ON COMMIT DELETE ROWS", "CREATE GLOBAL TEMPORARY TABLE x")]
    [DataRow("CREATE TABLE x AS SELECT * FROM t", "CREATE TABLE x")]
    [DataRow("CREATE BITMAP INDEX ix ON t (a)", "CREATE BITMAP INDEX ix")]
    [DataRow("CREATE OR REPLACE FORCE VIEW v AS SELECT 1 a FROM dual", "CREATE OR REPLACE FORCE VIEW v")]
    [DataRow("CREATE MATERIALIZED VIEW LOG ON t", "CREATE MATERIALIZED VIEW LOG")]
    [DataRow("CREATE PUBLIC SYNONYM s FOR t", "CREATE PUBLIC SYNONYM s")]
    [DataRow("CREATE DATABASE LINK filial CONNECT TO a IDENTIFIED BY b USING 'c'", "CREATE DATABASE LINK filial")]
    [DataRow("CREATE USER ana IDENTIFIED BY x", "CREATE USER ana")]
    [DataRow("ALTER TABLE x ADD (b NUMBER)", "ALTER TABLE x")]
    [DataRow("ALTER TABLE x DROP CONSTRAINT ck", "ALTER TABLE x")]
    [DataRow("ALTER SYSTEM KILL SESSION '1,2'", "ALTER SYSTEM")]
    [DataRow("ALTER USER ana ACCOUNT UNLOCK", "ALTER USER ana")]
    [DataRow("ALTER TRIGGER g DISABLE", "ALTER TRIGGER g")]
    [DataRow("DROP PROCEDURE p", "DROP PROCEDURE p")]
    [DataRow("FLASHBACK TABLE x TO BEFORE DROP", "FLASHBACK TABLE x")]
    [DataRow("RENAME a TO b", "RENAME a")]
    [DataRow("COMMENT ON TABLE x IS 'y'", "COMMENT")]
    [DataRow("GRANT ALL ON x TO y", "GRANT")]
    [DataRow("REVOKE ALL ON x FROM y", "REVOKE")]
    [DataRow("AUDIT ALL", "AUDIT")]
    public void Estrutura_vale_na_hora_e_exige_autorizacao(string script, string described)
    {
        foreach (var text in new[] { script, "SELECT 1 FROM dual; " + script + ";" })
        {
            var plan = Plan(text);
            Assert.IsNull(plan.Problem, plan.Problem?.Title);
            Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
            Assert.AreEqual(described, plan.DescribeStructure());
            Assert.IsFalse(plan.IsAuthorized || plan.CanRunWithoutTransaction);
            Assert.IsNull(plan.WordToType);
        }
    }

    [TestMethod]
    [DataRow("DROP TABLE vendas.pedidos PURGE", "vendas.pedidos")]
    [DataRow("DROP USER ana CASCADE", "ana")]
    [DataRow("DROP TYPE t FORCE; DROP TABLE x", "x")]
    [DataRow("DROP TABLE a; DROP TABLE b", "apagar")]
    [DataRow("TRUNCATE TABLE pedidos", "pedidos")]
    [DataRow("ALTER TABLE pedidos DROP COLUMN nota", "pedidos")]
    [DataRow("ALTER TABLE pedidos DROP (nota)", "pedidos")]
    [DataRow("ALTER TABLE pedidos SET UNUSED (nota)", "pedidos")]
    [DataRow("ALTER TABLE pedidos TRUNCATE PARTITION p1", "pedidos")]
    [DataRow("FLASHBACK TABLE pedidos TO TIMESTAMP SYSTIMESTAMP - 1", "pedidos")]
    [DataRow("PURGE TABLE pedidos", "pedidos")]
    [DataRow("PURGE RECYCLEBIN", "apagar")]
    public void Apagar_dados_pede_o_nome_por_escrito(string script, string word) => Assert.AreEqual(word, Plan(script).WordToType);

    /// <summary>O código tem ponto e vírgula dentro dele. Só a barra o termina.</summary>
    [TestMethod]
    [DataRow("CREATE OR REPLACE PROCEDURE vendas.fecha IS BEGIN DELETE FROM t; COMMIT; END;", "CREATE OR REPLACE PROCEDURE vendas.fecha", "PROCEDURE FECHA VENDAS")]
    [DataRow("create function \"Dobro\" (a number) return number is begin return a * 2; end;", "CREATE FUNCTION Dobro", "FUNCTION Dobro ")]
    [DataRow("CREATE OR REPLACE EDITIONABLE PACKAGE BODY p IS PROCEDURE a IS BEGIN NULL; END; END;", "CREATE OR REPLACE EDITIONABLE PACKAGE BODY p", "PACKAGE BODY P ")]
    [DataRow("CREATE OR REPLACE TRIGGER g BEFORE INSERT ON t FOR EACH ROW BEGIN :new.a := 1; END;", "CREATE OR REPLACE TRIGGER g", "TRIGGER G ")]
    [DataRow("CREATE TYPE lista AS TABLE OF NUMBER;", "CREATE TYPE lista", "TYPE LISTA ")]
    public void Criar_ou_alterar_codigo(string code, string described, string item)
    {
        var plan = Plan("SELECT 1 FROM dual;\n" + code + "\n/\nSELECT 2 FROM dual;");
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.HasCount(3, plan.Batches);
        Assert.AreEqual(code, plan.Batches[1].Text);
        Assert.AreEqual(ScriptMode.Immediate, plan.Mode);
        Assert.AreEqual(described, plan.DescribeStructure());
        Assert.IsNull(plan.WordToType);
        var created = plan.CreatedCode.Single();
        Assert.AreEqual(item, $"{created.Code.Type} {created.Code.Name} {created.Code.Schema}");
        Assert.AreEqual(2, created.Line);
    }

    [TestMethod]
    public void Sabe_em_que_linha_o_codigo_comeca()
    {
        // O servidor conta as linhas de um trigger a partir do corpo.
        Assert.AreEqual(4, Plan("CREATE OR REPLACE TRIGGER g\nBEFORE INSERT ON t\nFOR EACH ROW\nDECLARE\n x NUMBER;\nBEGIN\n NULL;\nEND;").CreatedCode.Single().Line);
        Assert.AreEqual(2, Plan("CREATE OR REPLACE\nPROCEDURE p IS\nBEGIN NULL; END;").CreatedCode.Single().Line);
        Assert.AreEqual(2, Plan("CREATE\nPACKAGE BODY p IS\nEND;").CreatedCode.Single().Line);

        // Compilar não traz o código no script.
        var compiled = Plan("ALTER PACKAGE vendas.p COMPILE BODY").CreatedCode.Single();
        Assert.AreEqual("PACKAGE BODY P VENDAS", $"{compiled.Code.Type} {compiled.Code.Name} {compiled.Code.Schema}");
        Assert.IsNull(compiled.Line);
        Assert.IsEmpty(Plan("ALTER TRIGGER g ENABLE").CreatedCode);
        Assert.IsEmpty(Plan("DROP PROCEDURE p").CreatedCode);
    }

    /// <summary>No Oracle, um comando de estrutura gravaria a alteração que ainda espera a confirmação.</summary>
    [TestMethod]
    [DataRow("UPDATE t SET a = 1 WHERE id = 1;\nCREATE TABLE x (a NUMBER)", "CREATE TABLE não pode ir junto com UPDATE")]
    [DataRow("CREATE TABLE x (a NUMBER);\nINSERT INTO x VALUES (1)", "CREATE TABLE não pode ir junto com INSERT")]
    [DataRow("BEGIN fecha; END;\n/\nDROP TABLE x", "DROP TABLE não pode ir junto com BEGIN")]
    public void Estrutura_nao_se_mistura_com_dados(string script, string title) => Assert.AreEqual(title, Plan(script).Problem!.Title);

    [TestMethod]
    [DataRow("SHUTDOWN IMMEDIATE", "SHUTDOWN")]
    [DataRow("STARTUP", "STARTUP")]
    public void Ligar_e_desligar_so_existe_no_SQLPlus(string script, string command) =>
        Assert.AreEqual($"{command} só existe no SQL*Plus e no SQL Developer", Plan(script).Problem!.Title);

    [TestMethod]
    public void Diz_o_esquema_certo()
    {
        Assert.AreEqual("VENDAS", Plan("CREATE TABLE vendas.x (a NUMBER)").DescribeDatabases("ATUAL"));
        Assert.AreEqual("ATUAL", Plan("CREATE TABLE x (a NUMBER)").DescribeDatabases("ATUAL"));
        Assert.IsTrue(Plan("DROP USER ana").ChangesServer);
        Assert.IsFalse(Plan("DROP TABLE ana").ChangesServer);
    }

    private static ScriptPlan Plan(string script) => OracleDialect.Instance.CreatePlan(script, 1);
}

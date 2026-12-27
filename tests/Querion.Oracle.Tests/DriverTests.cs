using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Oracle.Protocol;

namespace Querion.Oracle.Tests;

/// <summary>O driver contra um Oracle de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DriverTests : OracleTest
{
    [TestMethod]
    public void Entra_e_consulta()
    {
        using var session = TestServer.Open();
        TestContext.WriteLine($"Oracle {session.ServerVersion}");
        Assert.AreEqual("1", session.ReadOne("SELECT 1 FROM dual"));
    }

    [TestMethod]
    public void Senha_errada_e_servico_desconhecido()
    {
        Assert.AreEqual(1017, Assert.ThrowsExactly<OraException>(() => TestServer.Open(TestServer.Settings(password: "errada"))).Number);
        var refused = Assert.ThrowsExactly<OraConnectionException>(() => TestServer.Open(TestServer.Settings(service: "nao_existe")));
        Assert.AreEqual(OraProblem.Refused, refused.Problem);
        Assert.AreEqual(12514, refused.Number);
    }

    [TestMethod]
    [DataRow("0", "0")]
    [DataRow("-1", "-1")]
    [DataRow("123.45", "123.45")]
    [DataRow("-0.001", "-0.001")]
    [DataRow("1000000", "1000000")]
    [DataRow("12345678901234567890123456789012345678", "12345678901234567890123456789012345678")]
    [DataRow("CAST(NULL AS NUMBER)", null)]
    [DataRow("'ação €'", "ação €")]
    [DataRow("N'ação € 日本'", "ação € 日本")]
    [DataRow("CAST('ab' AS CHAR(4))", "ab  ")]
    [DataRow("DATE '2026-12-27'", "2026-12-27 00:00:00")]
    [DataRow("DATE '-4712-01-01'", "-4712-01-01 00:00:00")]
    [DataRow("TIMESTAMP '2026-12-27 10:20:30.5'", "2026-12-27 10:20:30.5")]
    [DataRow("TIMESTAMP '2026-12-27 22:20:30 -03:00'", "2026-12-27 22:20:30 -03:00")]
    [DataRow("INTERVAL '2-6' YEAR TO MONTH", "+02-06")]
    [DataRow("INTERVAL '-1 02:03:04.5' DAY TO SECOND", "-01 02:03:04.5")]
    [DataRow("CAST(1.5 AS BINARY_DOUBLE)", "1.5")]
    [DataRow("CAST(-2.25 AS BINARY_FLOAT)", "-2.25")]
    [DataRow("TO_CLOB('texto grande')", "texto grande")]
    [DataRow("TO_NCLOB('texto €')", "texto €")]
    [DataRow("TO_TIMESTAMP('2026-12-27 10:20:30.123456789', 'YYYY-MM-DD HH24:MI:SS.FF9')", "2026-12-27 10:20:30.123456789")]
    [DataRow("CAST(TIMESTAMP '2026-12-27 10:20:30 +00:00' AS TIMESTAMP WITH LOCAL TIME ZONE) - TIMESTAMP '2026-12-27 10:20:30 +00:00'", "+00 00:00:00")]
    [DataRow("EMPTY_CLOB()", null)]
    [DataRow("TO_CLOB(NULL)", null)]
    public void Le_cada_tipo(string expression, string? expected)
    {
        using var session = TestServer.Open();
        Assert.AreEqual(expected, session.ReadOne($"SELECT {expression} FROM dual"));
        Assert.AreEqual("2", session.ReadOne("SELECT 2 FROM dual"), "A resposta anterior não foi lida até o fim.");
    }

    [TestMethod]
    public void Le_bytes_e_endereco_da_linha()
    {
        using var session = TestServer.Open();
        CollectionAssert.AreEqual(new byte[] { 1, 0xAB }, (byte[])session.ReadRow("SELECT HEXTORAW('01AB') FROM dual")[0]!);
        CollectionAssert.AreEqual(new byte[] { 1, 0xAB }, (byte[])session.ReadRow("SELECT TO_BLOB(HEXTORAW('01AB')) FROM dual")[0]!);
        var row = session.ReadRow("SELECT ROWID, ROWIDTOCHAR(ROWID) FROM dual");
        Assert.AreEqual(row[1], row[0]);
    }

    [TestMethod]
    public void Le_muitas_linhas_e_valores_repetidos()
    {
        using var session = TestServer.Open();
        var result = session.Execute("SELECT LEVEL, 'igual', CASE WHEN MOD(LEVEL, 3) = 0 THEN NULL ELSE 'x' || LEVEL END FROM dual CONNECT BY LEVEL <= 2345");
        CollectionAssert.AreEqual(new[] { "LEVEL", "'IGUAL'" }, result.Columns.Take(2).Select(c => c.Name).ToArray());
        var expected = 1;
        while (true)
        {
            while (result.Rows.Count > 0)
            {
                var row = result.Rows.Dequeue();
                Assert.AreEqual(expected.ToString(), row[0]!.ToString());
                Assert.AreEqual("igual", row[1]);
                Assert.AreEqual(expected % 3 == 0 ? null : "x" + expected, row[2]);
                expected++;
            }

            if (!result.HasMore) break;
            session.Fetch(result);
        }

        Assert.AreEqual(2346, expected);
    }

    [TestMethod]
    public void Le_CLOB_grande_em_varias_linhas()
    {
        using var session = TestServer.Open();
        session.Execute(
            """
            CREATE OR REPLACE FUNCTION querion_clob(n NUMBER) RETURN CLOB IS c CLOB;
            BEGIN
              FOR i IN 1..n LOOP c := c || RPAD('ç', 10000, 'x'); END LOOP;
              RETURN c;
            END;
            """);
        var result = session.Execute("SELECT LEVEL, querion_clob(LEVEL) FROM dual CONNECT BY LEVEL <= 30");
        for (var line = 1; line <= 30; line++)
        {
            while (result.Rows.Count == 0) session.Fetch(result);
            var row = result.Rows.Dequeue();
            Assert.AreEqual(line.ToString(), row[0]!.ToString());
            StringAssert.StartsWith((string)row[1]!, "çx");
        }

        session.CloseCursor(result);
        Assert.AreEqual("3", session.ReadOne("SELECT 3 FROM dual"));
    }

    [TestMethod]
    public void Erro_diz_a_linha_e_a_sessao_continua()
    {
        using var session = TestServer.Open();
        var error = Assert.ThrowsExactly<OraException>(() => session.Execute("SELECT 1\nFROM\n  tabela_que_nao_existe"));
        Assert.AreEqual(942, error.Number);
        Assert.AreEqual(3, error.Line);
        StringAssert.Contains(error.Message, "ORA-00942");
        Assert.AreEqual("4", session.ReadOne("SELECT 4 FROM dual"));
    }

    /// <summary>O servidor aceita 300 cursores abertos. Uma aba pode ficar aberta o dia todo.</summary>
    [TestMethod]
    public void Muitos_comandos_na_mesma_sessao_nao_esgotam_os_cursores()
    {
        using var session = TestServer.Open();
        for (var i = 0; i < 400; i++)
        {
            session.Execute("BEGIN NULL; END;");
            Assert.ThrowsExactly<OraException>(() => session.Execute("SELECT * FROM tabela_que_nao_existe"));
            Assert.AreEqual(i.ToString(), session.ReadOne($"SELECT {i} FROM dual"));
        }
    }

    [TestMethod]
    public void Alteracao_so_vale_depois_de_gravar()
    {
        using var session = TestServer.Open();
        using var other = TestServer.Open();
        try
        {
            session.Execute("DROP TABLE querion_teste");
        }
        catch (OraException error) when (error.Number == 942)
        {
            // Primeira vez.
        }

        session.Execute("CREATE TABLE querion_teste (id NUMBER, nome VARCHAR2(20))");
        Assert.IsFalse(session.HasTransaction);
        Assert.AreEqual(3, session.Execute("INSERT INTO querion_teste SELECT LEVEL, 'a' FROM dual CONNECT BY LEVEL <= 3").RowsAffected);
        Assert.IsTrue(session.HasTransaction);
        Assert.AreEqual("0", other.ReadOne("SELECT COUNT(*) FROM querion_teste"));
        session.Rollback();
        Assert.IsFalse(session.HasTransaction);
        Assert.AreEqual("0", session.ReadOne("SELECT COUNT(*) FROM querion_teste"));

        session.Execute("INSERT INTO querion_teste VALUES (1, 'b')");
        session.Commit();
        Assert.AreEqual("1", other.ReadOne("SELECT COUNT(*) FROM querion_teste"));
        Assert.AreEqual(0, session.Execute("UPDATE querion_teste SET nome = 'c' WHERE id = 99").RowsAffected);
        session.Rollback();
        session.Execute("DROP TABLE querion_teste");
    }

    [TestMethod]
    public void Bloco_PLSQL_roda()
    {
        using var session = TestServer.Open();
        session.Execute("BEGIN NULL; END;");
        var error = Assert.ThrowsExactly<OraException>(() => session.Execute("BEGIN\n  RAISE_APPLICATION_ERROR(-20001, 'não pode');\nEND;"));
        Assert.AreEqual(20001, error.Number);
        StringAssert.Contains(error.Message, "não pode");
    }

    [TestMethod]
    public void Cancelar_para_o_comando_e_a_sessao_continua()
    {
        using var session = TestServer.Open();
        for (var i = 0; i < 3; i++)
        {
            var clock = Stopwatch.StartNew();
            using var timer = new Timer(_ => session.RequestCancel(), null, 500, Timeout.Infinite);
            var error = Assert.ThrowsExactly<OraException>(
                () => session.Execute(TestServer.Endless));
            Assert.AreEqual(1013, error.Number);
            TestContext.WriteLine($"Parou em {clock.ElapsedMilliseconds - 500} ms");
            Assert.IsLessThan(3000, clock.ElapsedMilliseconds);
            Assert.AreEqual("5", session.ReadOne("SELECT 5 FROM dual"));
        }
    }

    [TestMethod]
    public void Cancelar_no_fim_nao_atinge_o_proximo_comando()
    {
        using var session = TestServer.Open();
        for (var i = 0; i < 200; i++)
        {
            var delay = i % 20;
            var cancel = Task.Run(() =>
            {
                Thread.SpinWait(delay * 1500);
                session.RequestCancel();
            });
            try
            {
                session.Execute("SELECT 1 FROM dual");
            }
            catch (Exception error) when (error is OraException { Number: 1013 } or OperationCanceledException)
            {
                // O cancelamento chegou a tempo.
            }

            cancel.Wait();
            Assert.AreEqual("6", session.ReadOne("SELECT 6 FROM dual"));
        }
    }
}

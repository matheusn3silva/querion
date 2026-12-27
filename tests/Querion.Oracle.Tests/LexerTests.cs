using System.Diagnostics;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

[TestClass]
public sealed class LexerTests
{
    /// <summary>Cada parte esperada vem separada por "|".</summary>
    [TestMethod]
    [DataRow("SELECT 1; SELECT 2", "SELECT 1|SELECT 2")]
    [DataRow("SELECT 1;;  ;\n-- nada\n;", "SELECT 1")]
    [DataRow("SELECT ';' ; SELECT 2", "SELECT ';'|SELECT 2")]
    [DataRow("SELECT 'it''s; x'; SELECT 2", "SELECT 'it''s; x'|SELECT 2")]
    [DataRow(@"SELECT '\'; SELECT 2", @"SELECT '\'|SELECT 2")]
    [DataRow("SELECT q'[it's; x]'; SELECT 2", "SELECT q'[it's; x]'|SELECT 2")]
    [DataRow("SELECT Q'!a';!', nq'{b';}', n'c;'; SELECT 2", "SELECT Q'!a';!', nq'{b';}', n'c;'|SELECT 2")]
    [DataRow("SELECT q''a;b''; SELECT 2", "SELECT q''a;b''|SELECT 2")]
    [DataRow("SELECT faq'x'; SELECT 2", "SELECT faq'x'|SELECT 2")]
    [DataRow("SELECT \"a;b\"; SELECT 2", "SELECT \"a;b\"|SELECT 2")]
    [DataRow("SELECT 1 /* a /* ; */; SELECT 2", "SELECT 1|SELECT 2")]
    [DataRow("SELECT 1 +--;\r\n 2; SELECT 2", "SELECT 1 +--;\r\n 2|SELECT 2")]
    [DataRow("SELECT 1\n/\nSELECT 2\n /  \n", "SELECT 1|SELECT 2")]
    [DataRow("INSERT INTO t VALUES (1);\n/\n", "INSERT INTO t VALUES (1)")]
    [DataRow("SELECT 4 / 2, 6\n / 3 FROM dual", "SELECT 4 / 2, 6\n / 3 FROM dual")]
    [DataRow("SELECT '\n/\n' FROM dual", "SELECT '\n/\n' FROM dual")]
    [DataRow("BEGIN a; b; END;", "BEGIN a; b; END;")]
    [DataRow("BEGIN a; END;\r\n/\r\nSELECT 2;\r\nDECLARE x NUMBER; BEGIN c; END;\r\n/", "BEGIN a; END;|SELECT 2|DECLARE x NUMBER; BEGIN c; END;")]
    [DataRow("-- a\n<<x>>\nBEGIN a; END;\n/", "<<x>>\nBEGIN a; END;")]
    [DataRow("WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual\n/\nSELECT 2", "WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual|SELECT 2")]
    [DataRow("SELECT 'sem fim; SELECT 2", "SELECT 'sem fim; SELECT 2")]
    public void Separa_um_comando_por_envio(string script, string expected)
    {
        var parts = OracleDialect.Instance.Split(script).Select(b => b.Text).ToArray();
        CollectionAssert.AreEqual(expected.Split('|'), parts, string.Join("|", parts));
    }

    [TestMethod]
    public void Cada_comando_sabe_a_sua_linha()
    {
        var lines = OracleDialect.Instance.Split("-- um\r\nSELECT 1;\r\n\r\nBEGIN\r\n a;\r\nEND;\r\n/\r\n/* a\n b */ SELECT 4").Select(b => b.FirstLine);
        Assert.AreEqual("2,4,9", string.Join(",", lines));
    }

    [TestMethod]
    [DataRow("SELECT 'a', q'[b']', nq'<c>', \"d\" -- e\n/* f */ FROM t$x# WHERE x = 1.5e-3 AND y = :1;")]
    [DataRow("FOR i IN 1..10 LOOP")]
    [DataRow("'")]
    [DataRow("q'")]
    [DataRow("q'[")]
    [DataRow("nq'")]
    [DataRow("/*/")]
    [DataRow("..")]
    [DataRow("")]
    [DataRow("ação\u00A0€ 😀 'x'")]
    public void Os_pedacos_somam_o_texto_inteiro(string script)
    {
        var rebuilt = string.Concat(OracleLexer.Tokenize(script).Select(t => script.Substring(t.Start, t.Length)));
        Assert.AreEqual(script, rebuilt);
    }

    [TestMethod]
    [DataRow("'a")]
    [DataRow("\"a")]
    [DataRow("q'[a'")]
    [DataRow("q' a '")]
    [DataRow("/* a")]
    [DataRow("/*/")]
    [DataRow("-- a\rb")]
    [DataRow("a\0b")]
    public void O_que_pode_ser_lido_de_outra_forma_e_duvidoso(string script) =>
        Assert.IsTrue(OracleLexer.Tokenize(script).Any(t => t.IsDoubtful));

    [TestMethod]
    public void Um_script_grande_e_lido_em_pouco_tempo()
    {
        var script = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"INSERT INTO pedidos VALUES ({i}, 'texto');\r\n"));
        var clock = Stopwatch.StartNew();
        var plan = OracleDialect.Instance.CreatePlan(script, 1);
        Assert.HasCount(20_000, plan.Batches);
        Assert.AreEqual(20_000, plan.Batches[19_999].FirstLine);
        Assert.IsLessThan(5_000, clock.ElapsedMilliseconds);
    }
}

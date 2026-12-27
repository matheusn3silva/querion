using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

[TestClass]
public sealed class LexerTests
{
    /// <summary>Cada parte esperada vem separada por "|".</summary>
    [TestMethod]
    [DataRow("SELECT 1; SELECT 2", "SELECT 1|SELECT 2")]
    [DataRow("SELECT 1;;  ;\n-- nada\n;", "SELECT 1")]
    [DataRow("SELECT ';' ; SELECT 2", "SELECT ';' |SELECT 2")]
    [DataRow("SELECT 'it''s; x'; SELECT 2", "SELECT 'it''s; x'|SELECT 2")]
    [DataRow(@"SELECT '\'; SELECT 2", @"SELECT '\'|SELECT 2")]
    [DataRow(@"SELECT E'\'; DELETE FROM t; --'; SELECT 2", @"SELECT E'\'; DELETE FROM t; --'|SELECT 2")]
    [DataRow("SELECT E'a'\n'\\'; x'; SELECT 2", "SELECT E'a'\n'\\'; x'|SELECT 2")]
    [DataRow("SELECT E'a' -- c\n '\\'; x'; SELECT 2", "SELECT E'a' -- c\n '\\'; x'|SELECT 2")]
    [DataRow("SELECT E'a' '\\'; SELECT 2", "SELECT E'a' '\\'|SELECT 2")]
    [DataRow(@"SELECT nomE'\'; SELECT 2", @"SELECT nomE'\'|SELECT 2")]
    [DataRow(@"SELECT 1E'\'; x'; SELECT 2", @"SELECT 1E'\'; x'|SELECT 2")]
    [DataRow("SELECT \"a;\"\"b\"; SELECT 2", "SELECT \"a;\"\"b\"|SELECT 2")]
    [DataRow("SELECT U&\"a;b\", U&'c;d'; SELECT 2", "SELECT U&\"a;b\", U&'c;d'|SELECT 2")]
    [DataRow("DO $$ BEGIN a; END $$; SELECT 2", "DO $$ BEGIN a; END $$|SELECT 2")]
    [DataRow("DO $x$ a; $$ ; $y$ $x$; SELECT 2", "DO $x$ a; $$ ; $y$ $x$|SELECT 2")]
    [DataRow("DO $x$ $$x$; SELECT 2", "DO $x$ $$x$|SELECT 2")]
    [DataRow("SELECT a$b$; SELECT c$b$", "SELECT a$b$|SELECT c$b$")]
    [DataRow("SELECT $1; SELECT $2", "SELECT $1|SELECT $2")]
    [DataRow("SELECT 1 /* a /* ; */ ; */; SELECT 2", "SELECT 1 /* a /* ; */ ; */|SELECT 2")]
    [DataRow("SELECT 1 -- ; a\r; SELECT 2", "SELECT 1 -- ; a\r|SELECT 2")]
    [DataRow("SELECT 1 +--;\n 2; SELECT 2", "SELECT 1 +--;\n 2|SELECT 2")]
    [DataRow("SELECT (1; 2)", "SELECT (1|2)")]
    [DataRow("SELECT 'sem fim; SELECT 2", "SELECT 'sem fim; SELECT 2")]
    public void Separa_um_comando_por_envio(string script, string expected)
    {
        var parts = PostgresDialect.Instance.Split(script).Select(b => b.Text).ToArray();
        CollectionAssert.AreEqual(expected.Split('|'), parts, string.Join("|", parts));
    }

    [TestMethod]
    public void Cada_comando_sabe_a_sua_linha()
    {
        var lines = PostgresDialect.Instance.Split("-- um\r\nSELECT 1;\r\n\r\nSELECT\r\n 2; SELECT 3;\n/* a\n b */ SELECT 4").Select(b => b.FirstLine);
        Assert.AreEqual("2,4,5,7", string.Join(",", lines));
    }

    [TestMethod]
    [DataRow("SELECT 'a', E'\\'', $$x$$, \"b\" -- c\n/* d */ FROM t WHERE x = 1.5e-3 AND y::text <> $1;")]
    [DataRow("'")]
    [DataRow("E'\\")]
    [DataRow("$a$")]
    [DataRow("/* /* */")]
    [DataRow("$")]
    [DataRow("U&")]
    [DataRow("")]
    [DataRow("ação\u00A0€ 😀 'x'")]
    public void Os_pedacos_somam_o_texto_inteiro(string script)
    {
        var rebuilt = string.Concat(PostgresLexer.Tokenize(script).Select(t => script.Substring(t.Start, t.Length)));
        Assert.AreEqual(script, rebuilt);
    }

    /// <summary>O servidor lê o espaço da web como parte do nome. Separar ali esconderia o que ele vai executar.</summary>
    [TestMethod]
    public void Espaco_especial_faz_parte_do_nome()
    {
        var token = PostgresLexer.Tokenize("a\u00A0b").Single();
        Assert.AreEqual(SqlTokenKind.Word, token.Kind);
    }

    [TestMethod]
    [DataRow("'a")]
    [DataRow("\"a")]
    [DataRow("E'a\\'")]
    [DataRow("$x$ a $y$")]
    [DataRow("/* a /* b */")]
    [DataRow("a\0b")]
    public void O_que_nao_fecha_e_duvidoso(string script) => Assert.IsTrue(PostgresLexer.Tokenize(script).Any(t => t.IsDoubtful));

    [TestMethod]
    public void Um_script_grande_e_lido_em_pouco_tempo()
    {
        var script = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"INSERT INTO pedidos VALUES ({i}, 'texto');\r\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var plan = PostgresDialect.Instance.CreatePlan(script, 1);
        Assert.HasCount(20_000, plan.Batches);
        Assert.AreEqual(20_000, plan.Batches[19_999].FirstLine);
        Assert.IsLessThan(5_000, clock.ElapsedMilliseconds);
    }
}

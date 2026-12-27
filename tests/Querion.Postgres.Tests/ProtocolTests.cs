using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Postgres.Protocol;

namespace Querion.Postgres.Tests;

[TestClass]
public sealed class ProtocolTests
{
    private const string Nonce = "rOprNGfwEbeRWgbNEkqO";

    private const string Challenge = "r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096";

    /// <summary>Exemplo oficial da RFC 7677.</summary>
    [TestMethod]
    public void Login_SCRAM_igual_ao_da_norma()
    {
        var password = Encoding.UTF8.GetBytes("pencil");
        var scram = new Scram(password, Nonce, "user");
        Assert.AreEqual("n,,n=user,r=" + Nonce, scram.FirstMessage);
        Assert.AreEqual(
            "c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=", scram.Answer(Challenge));
        CollectionAssert.AreEqual(new byte[6], password, "A senha continua na memória.");
        Assert.IsFalse(scram.IsVerified);
        scram.Verify("v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=");
        Assert.IsTrue(scram.IsVerified);
    }

    [TestMethod]
    [DataRow("r=outro,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096")]
    [DataRow("r=rOprNGfwEbeRWgbNEkqO,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096")]
    [DataRow("r=rOprNGfwEbeRWgbNEkqOx,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=0")]
    [DataRow("r=rOprNGfwEbeRWgbNEkqOx,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=2000000000")]
    [DataRow("r=rOprNGfwEbeRWgbNEkqOx,s=*,i=4096")]
    [DataRow("r=rOprNGfwEbeRWgbNEkqOx,i=4096")]
    [DataRow("")]
    public void Desafio_invalido_e_recusado(string challenge) =>
        AssertProblem(PgProblem.WrongProof, () => new Scram([1], Nonce).Answer(challenge));

    [TestMethod]
    public void Servidor_que_nao_conhece_a_senha_e_recusado()
    {
        var scram = new Scram(Encoding.UTF8.GetBytes("pencil"), Nonce, "user");
        AssertProblem(PgProblem.WrongProof, () => scram.Verify("v="));
        scram.Answer(Challenge);
        AssertProblem(PgProblem.WrongProof, () => scram.Verify("v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G5="));
        AssertProblem(PgProblem.WrongProof, () => scram.Verify("e=other-error"));
        Assert.IsFalse(scram.IsVerified);
    }

    [TestMethod]
    [DataRow("servidor-exemplo", "servidor-exemplo", 5432)]
    [DataRow(" servidor-exemplo:5433 ", "servidor-exemplo", 5433)]
    [DataRow("servidor-exemplo,5433", "servidor-exemplo", 5433)]
    [DataRow("127.0.0.1:6000", "127.0.0.1", 6000)]
    [DataRow("::1", "::1", 5432)]
    [DataRow("[::1]", "::1", 5432)]
    [DataRow("[::1]:5433", "::1", 5433)]
    [DataRow("servidor-exemplo:0", "servidor-exemplo:0", 5432)]
    [DataRow("servidor-exemplo:99999", "servidor-exemplo:99999", 5432)]
    public void Entende_o_servidor_com_a_porta(string server, string host, int port)
    {
        PgOptions.ParseServer(server, out var foundHost, out var foundPort);
        Assert.AreEqual(host, foundHost);
        Assert.AreEqual(port, foundPort);
    }

    [TestMethod]
    [DataRow(1700, "12345678901234567890123456789012345678901234567890.10", "12345678901234567890123456789012345678901234567890,10")]
    [DataRow(1700, "NaN", "NaN")]
    [DataRow(20, "-5", "-5")]
    [DataRow(701, "0.1", "0,1")]
    [DataRow(701, "1e-07", "1e-07")]
    [DataRow(701, "Infinity", "Infinity")]
    [DataRow(16, "t", "true")]
    [DataRow(16, "f", "false")]
    [DataRow(1082, "2026-12-27", "27/12/2026")]
    [DataRow(1082, "infinity", "infinity")]
    [DataRow(1082, "0044-03-15 BC", "0044-03-15 BC")]
    [DataRow(1082, "10000-01-01", "10000-01-01")]
    [DataRow(1114, "2026-12-27 10:42:20", "27/12/2026 10:42:20")]
    [DataRow(1114, "2026-12-27 10:42:20.123456", "27/12/2026 10:42:20,123456")]
    [DataRow(1184, "2026-12-27 10:42:20.5-03", "27/12/2026 10:42:20,5 -03:00")]
    [DataRow(1184, "2026-12-27 10:42:20+05:30", "27/12/2026 10:42:20 +05:30")]
    [DataRow(1184, "1900-01-01 00:00:00-03:06:28", "1900-01-01 00:00:00-03:06:28")]
    [DataRow(25, "", "")]
    [DataRow(17, @"\xdeadbeef", @"\xdeadbeef")]
    public void Mostra_o_valor_exato_no_formato_do_Windows(int type, string sent, string shown)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR", useUserOverride: false);
        try
        {
            Assert.AreEqual(shown, CellText.FormatFull(PgValues.Convert(type, sent), PgValues.NameOf(type)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    [DataRow("abc", 3, 3)]
    [DataRow("ab€", 3, 2)]
    [DataRow("ab€", 4, 2)]
    [DataRow("ab€", 5, 5)]
    [DataRow("a😀", 4, 1)]
    [DataRow("a😀", 5, 5)]
    [DataRow("aé", 2, 1)]
    public void O_corte_nao_quebra_um_caractere(string text, int size, int whole)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Array.Resize(ref bytes, size);
        Assert.AreEqual(whole, PgValues.WholeCharacters(bytes));
    }

    [TestMethod]
    [DataRow("SELECT 1", "8", 1)]
    [DataRow("SELECT\r\n x", "10", 2)]
    [DataRow("SELECT '😀😀😀',\n\n x", "17", 3)]
    [DataRow("SELECT\n1", null, 1)]
    [DataRow("SELECT\n1", "999", 2)]
    public void Acha_a_linha_do_erro(string sql, string? position, int line)
    {
        var fields = new Dictionary<char, string> { ['C'] = "42703", ['M'] = "x" };
        if (position is not null) fields['P'] = position;
        var error = new PgException(fields);
        error.Locate(sql);
        Assert.AreEqual(line, error.Line);
    }

    private static void AssertProblem(PgProblem problem, Action action) =>
        Assert.AreEqual(problem, Assert.ThrowsExactly<PgConnectionException>(action).Problem);
}

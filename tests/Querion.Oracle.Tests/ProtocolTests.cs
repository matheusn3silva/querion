using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Oracle.Protocol;

namespace Querion.Oracle.Tests;

/// <summary>O que dá para conferir do protocolo sem um servidor.</summary>
[TestClass]
public sealed class ProtocolTests
{
    [TestMethod]
    [DataRow("80", "0")]
    [DataRow("C102", "1")]
    [DataRow("C2021803", "123.02")]
    [DataRow("C20218", "123")]
    [DataRow("C202", "100")]
    [DataRow("C002", "0.01")]
    [DataRow("BF02", "0.0001")]
    [DataRow("C00B", "0.1")]
    [DataRow("3E6466", "-1")]
    [DataRow("3D644E66", "-123")]
    [DataRow("3F5B66", "-0.1")]
    public void Le_numeros(string bytes, string expected) => Assert.AreEqual(expected, OraValues.ReadNumber(OraLogin.FromHex(bytes)));

    [TestMethod]
    [DataRow("servidor-exemplo", "servidor-exemplo", 1521, "")]
    [DataRow("servidor-exemplo:1522", "servidor-exemplo", 1522, "")]
    [DataRow("servidor-exemplo:1522/VENDAS", "servidor-exemplo", 1522, "VENDAS")]
    [DataRow("//servidor-exemplo/VENDAS", "servidor-exemplo", 1521, "VENDAS")]
    [DataRow("[::1]:1522/VENDAS", "::1", 1522, "VENDAS")]
    [DataRow("::1", "::1", 1521, "")]
    [DataRow("tcps://servidor-exemplo", "servidor-exemplo", 2484, "", true)]
    [DataRow("TCPS://servidor-exemplo:1522/VENDAS", "servidor-exemplo", 1522, "VENDAS", true)]
    [DataRow("servidor-exemplo:2484", "servidor-exemplo", 2484, "", true)]
    public void Entende_o_servidor(string text, string host, int port, string service, bool usesTls = false)
    {
        var actualTls = OraOptions.ParseServer(text, out var actualHost, out var actualPort, out var actualService);
        Assert.AreEqual((host, port, service, usesTls), (actualHost, actualPort, actualService, actualTls));
    }

    [TestMethod]
    [DataRow("x)(SERVICE_NAME=outro", "O servidor ou o serviço tem um caractere que não é aceito")]
    [DataRow("", "Falta o nome do serviço")]
    public void Recusa_servico_que_mudaria_o_pedido(string service, string title)
    {
        var options = new OraOptions("servidor-exemplo", 1521, service, "u", null, false, false);
        var described = new OracleProvider().Describe(Assert.ThrowsExactly<OraConnectionException>(options.Describe), null);
        Assert.AreEqual(title, described.Title);
        Assert.AreEqual("", described.Original, "Não é uma mensagem do Oracle.");
    }

    [TestMethod]
    [DataRow("SELECT 1", "SELECT")]
    [DataRow("  -- a\n /* b\n */ (select 1 from dual)", "SELECT")]
    [DataRow("<<inicio>> BEGIN NULL; END;", "<<")]
    [DataRow("/* sem fim", "")]
    public void Acha_a_primeira_palavra(string sql, string expected) => Assert.AreEqual(expected, OraSession.FirstWord(sql));

    /// <summary>Exemplos públicos de PBKDF2 com SHA-512: senha "password", sal "salt".</summary>
    [TestMethod]
    [DataRow(1, "867F70CF1ADE02CFF3752599A3A53DC4AF34C7A669815AE5D513554E1C8CF252C02D470A285A0501BAD999BFE943C08F050235D7D68B1DA55E63F73B60A57FCE")]
    [DataRow(4096, "D197B1B33DB0143E018B12F3D1D1479E6CDEBDCC97C5C0F87F6902E072F457B5143F30602641B3D55CD335988CB36B84376060ECD532E039B742A239434AF2D5")]
    public void Deriva_a_chave(int iterations, string expected) => Assert.AreEqual(
        expected, OraLogin.ToHex(OraLogin.Derive(Encoding.ASCII.GetBytes("password"), Encoding.ASCII.GetBytes("salt"), 64, iterations)));

    [TestMethod]
    public void Recusa_servidor_que_nao_prova_a_senha()
    {
        var challenge = new Dictionary<string, string>
        {
            ["AUTH_VFR_DATA"] = "00112233445566778899",
            ["AUTH_SESSKEY"] = new('A', 96),
        };
        var login = new OraLogin(Encoding.UTF8.GetBytes("senha-de-teste"), 0xB152, challenge);
        Assert.IsNull(login.SpeedyKey);
        foreach (var answer in new[] { new Dictionary<string, string>(), new() { ["AUTH_SVR_RESPONSE"] = new string('B', 96) } })
        {
            Assert.AreEqual(OraProblem.WrongProof, Assert.ThrowsExactly<OraConnectionException>(() => login.Verify(answer)).Problem);
        }

        Assert.AreEqual(OraProblem.UnsupportedLogin, Assert.ThrowsExactly<OraConnectionException>(() => new OraLogin([1], 0x939, challenge)).Problem);
    }

    [TestMethod]
    [DataRow(OraCapabilities.Version12 - 1, false)]
    [DataRow(OraCapabilities.Version12, true)]
    [DataRow(OraCapabilities.Newest, true)]
    public void Cada_tipo_vai_uma_vez_so(int version, bool hasNewSummary)
    {
        var types = OraCapabilities.Types((byte)version).Select(t => t.Type).ToList();
        CollectionAssert.AllItemsAreUnique(types);
        Assert.AreEqual(hasNewSummary, types.Contains(612), "O formato do fim de cada resposta não é o que o driver espera.");
        Assert.IsTrue(new[] { 1, 2, 8, 12, 23, 24, 96, 100, 101, 112, 113, 180, 181, 182, 183, 208, 231, 252 }.Except([252]).All(types.Contains));
    }
}

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Sql;

[TestClass]
public sealed class BatchSplitterTests
{
    [TestMethod]
    [DataRow("SELECT 1\r\nGO\r\nSELECT 2")]
    [DataRow("SELECT 1\n  go  \nSELECT 2")]
    [DataRow("SELECT 1\nGO -- fim do lote\nSELECT 2")]
    [DataRow("GO\nSELECT 1\nGO\nGO\nSELECT 2\nGO")]
    public void Separa_em_dois(string script)
    {
        var batches = BatchSplitter.Split(script).Select(b => b.Text.Trim()).ToArray();
        CollectionAssert.AreEqual(new[] { "SELECT 1", "SELECT 2" }, batches);
    }

    [TestMethod]
    [DataRow("SELECT 1 GO")]
    [DataRow("SELECT 'a\nGO\nb'")]
    [DataRow("SELECT 1 /*\nGO\n*/")]
    [DataRow("SELECT 1 -- \r\n AS [\nGO\n]")]
    [DataRow("SELECT 1\nGOTO x")]
    [DataRow("SELECT 1\nGO SELECT 2")]
    [DataRow("SELECT 1\nGO 0")]
    [DataRow("SELECT 1\nGO 2 3")]
    public void Nao_separa(string script) => Assert.HasCount(1, BatchSplitter.Split(script));

    [TestMethod]
    [DataRow("")]
    [DataRow("GO")]
    [DataRow("-- só comentário\nGO\n/* outro */")]
    public void Sem_lote(string script) => Assert.IsEmpty(BatchSplitter.Split(script));

    [TestMethod]
    public void Le_a_quantidade_de_repeticoes()
    {
        var batches = BatchSplitter.Split("SELECT 1\nGO 5\nSELECT 2");
        Assert.AreEqual(5, batches[0].Repeat);
        Assert.AreEqual(1, batches[1].Repeat);
    }

    [TestMethod]
    public void A_linha_do_lote_bate_com_a_do_script()
    {
        const string script = "SELECT 1\r\nGO\r\n\r\nSELECT x";
        var batch = BatchSplitter.Split(script)[1];
        var line = batch.FirstLine + BatchSplitter.LineAt(batch.Text, batch.Text.IndexOf('S')) - 1;
        Assert.AreEqual(4, line);
    }

    [TestMethod]
    public void Os_pedacos_somam_o_script_inteiro()
    {
        const string script = "SELECT 'a''b', [c]]d] /* x /* y */ */ -- z\r\nFROM t WHERE n >= 1.5e3 AND h = 0xAF";
        var rebuilt = string.Concat(SqlLexer.Tokenize(script).Select(t => script.Substring(t.Start, t.Length)));
        Assert.AreEqual(script, rebuilt);
    }
}

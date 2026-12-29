using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Profiles;

namespace Querion.Core.Tests.Profiles;

[TestClass]
public sealed class ScriptFolderTests
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "querion-teste-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Limpa()
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    [TestMethod]
    public void Salva_le_renomeia_e_exclui()
    {
        var folder = new ScriptFolder(path);
        Assert.IsEmpty(folder.List());
        Assert.IsFalse(Directory.Exists(path));

        folder.Save("Pedidos do dia", "SELECT 'ação'\r\nGO");
        folder.Save("Pedidos do dia", "SELECT 'ação 2'\r\nGO");
        folder.Save("abertos", "SELECT 1");
        File.WriteAllText(Path.Combine(path, "leia.txt"), "não é script");
        File.WriteAllText(Path.Combine(path, "backup.sqlite"), "não é script");
        CollectionAssert.AreEqual(new[] { "abertos", "Pedidos do dia" }, (System.Collections.ICollection)folder.List());
        Assert.AreEqual("SELECT 'ação 2'\r\nGO", folder.Read("Pedidos do dia"));

        folder.Rename("Pedidos do dia", "PEDIDOS do dia");
        Assert.ThrowsExactly<IOException>(() => folder.Rename("abertos", "pedidos do dia"));
        folder.Delete("abertos");
        CollectionAssert.AreEqual(new[] { "PEDIDOS do dia" }, (System.Collections.ICollection)folder.List());
    }

    [TestMethod]
    public void Entende_os_arquivos_de_outros_programas()
    {
        Directory.CreateDirectory(path);
        const string text = "SELECT 'ação'";
        Write("utf8", new UTF8Encoding(false).GetBytes(text));
        Write("utf16", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)]);
        var folder = new ScriptFolder(path);
        Assert.AreEqual(text, folder.Read("utf8"));
        Assert.AreEqual(text, folder.Read("utf16"));
#if NETFRAMEWORK
        Write("antigo", Encoding.GetEncoding(1252).GetBytes(text));
        Assert.AreEqual(text, folder.Read("antigo"));
#endif
        Write("grande", new byte[ScriptFolder.MaximumBytes + 1]);
        Assert.ThrowsExactly<IOException>(() => folder.Read("grande"));

        void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(path, name + ".sql"), bytes);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow(" x")]
    [DataRow("x.")]
    [DataRow(@"..\fora")]
    [DataRow("C:x")]
    [DataRow("a/b")]
    [DataRow("nul")]
    [DataRow("Com1.antigo")]
    public void Recusa_nomes_que_nao_servem_para_um_arquivo(string name)
    {
        Assert.IsNotNull(ScriptFolder.FindProblem(name));
        Assert.ThrowsExactly<IOException>(() => new ScriptFolder(path).Save(name, "x"));
        Assert.IsFalse(Directory.Exists(path));
    }
}

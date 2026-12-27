using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Profiles;

namespace Querion.Core.Tests.Profiles;

[TestClass]
public sealed class ConnectionStoreTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "querion-teste-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(folder, "conexoes.json");

    [TestCleanup]
    public void Limpa()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void So_cria_arquivo_quando_o_usuario_salva()
    {
        Assert.IsEmpty(new ConnectionStore(FilePath).Connections);
        Assert.IsFalse(Directory.Exists(folder));
    }

    [TestMethod]
    public void Guarda_e_le_de_novo()
    {
        new ConnectionStore(FilePath).Save(Create("1", "Cliente \"A\" ção\n\\", @"servidor\SQLEXPRESS", null, ConnectionColor.Ochre));
        var saved = new ConnectionStore(FilePath).Connections.Single();
        Assert.AreEqual("Cliente \"A\" ção\n\\", saved.Name);
        Assert.AreEqual(@"servidor\SQLEXPRESS", saved.Server);
        Assert.IsNull(saved.User);
        Assert.AreEqual(ConnectionColor.Ochre, saved.Color);
        CollectionAssert.AreEqual(new[] { FilePath }, Directory.GetFiles(folder));
    }

    [TestMethod]
    public void Troca_e_remove_pelo_codigo()
    {
        var store = new ConnectionStore(FilePath);
        store.Save(Create("1", "A"));
        store.Save(Create("2", "B"));
        store.Save(Create("1", "A2"));
        store.Remove("2");
        Assert.AreEqual("A2", new ConnectionStore(FilePath).Connections.Single().Name);
    }

    [TestMethod]
    public void Duas_janelas_nao_apagam_a_conexao_uma_da_outra()
    {
        var first = new ConnectionStore(FilePath);
        var second = new ConnectionStore(FilePath);
        first.Save(Create("1", "A"));
        second.Save(Create("2", "B"));
        Assert.HasCount(2, new ConnectionStore(FilePath).Connections);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("{\"conexoes\": 1}")]
    [DataRow("{\"conexoes\": [}")]
    public void Arquivo_estragado_nao_impede_o_uso_nem_e_perdido(string content)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, content);
        var store = new ConnectionStore(FilePath);
        Assert.IsEmpty(store.Connections);
        Assert.IsNotNull(store.LoadError);

        store.Save(Create("1", "A"));
        Assert.HasCount(1, new ConnectionStore(FilePath).Connections);
        Assert.AreEqual(content, File.ReadAllText(FilePath + ".invalido"));
    }

    [TestMethod]
    public void JSON_profundo_demais_e_recusado() =>
        Assert.ThrowsExactly<FormatException>(() => JsonReader.Parse(new string('[', 100_000)));

    private static SavedConnection Create(
        string id, string name, string server = "servidor-exemplo", string? user = "sa", ConnectionColor color = ConnectionColor.Blue) =>
        new(id, name, server, "Vendas", user, color, null);
}

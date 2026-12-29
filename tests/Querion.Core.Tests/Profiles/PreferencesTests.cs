using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Profiles;

namespace Querion.Core.Tests.Profiles;

[TestClass]
public sealed class PreferencesTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "querion-teste-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(folder, "preferencias.json");

    [TestCleanup]
    public void Limpa()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void Sem_arquivo_vale_o_padrao_e_nada_e_criado()
    {
        var preferences = new Preferences(FilePath);
        Assert.IsEmpty(preferences.Shortcuts);
        Assert.AreEqual(Path.Combine(folder, "scripts", "oracle"), preferences.GetScriptFolder("oracle"));
        Assert.IsFalse(Directory.Exists(folder));
    }

    [TestMethod]
    public void Um_programa_nao_apaga_o_que_o_outro_gravou()
    {
        var one = new Preferences(FilePath);
        var other = new Preferences(FilePath);
        one.SetShortcuts(new Dictionary<string, string> { ["executar"] = "F6", ["script:a:x"] = "Ctrl+1" }, id => !id.StartsWith("script:b", StringComparison.Ordinal));
        other.SetScriptFolder("oracle", @"D:\Meus ""scripts""");
        other.SetShortcuts(new Dictionary<string, string> { ["script:b:y"] = "Ctrl+1" }, id => id.StartsWith("script:b", StringComparison.Ordinal));

        var read = new Preferences(FilePath);
        Assert.AreEqual("F6", read.Shortcuts["executar"]);
        Assert.AreEqual("Ctrl+1", read.Shortcuts["script:a:x"]);
        Assert.AreEqual("Ctrl+1", read.Shortcuts["script:b:y"]);
        Assert.AreEqual(@"D:\Meus ""scripts""", read.GetScriptFolder("oracle"));
        Assert.HasCount(1, Directory.GetFiles(folder));
    }

    [TestMethod]
    public void Arquivo_estragado_nao_impede_o_uso_e_nao_se_perde()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, "{ estragado");
        var preferences = new Preferences(FilePath);
        Assert.IsEmpty(preferences.Shortcuts);
        preferences.SetScriptFolder("oracle", @"D:\x");
        Assert.AreEqual("{ estragado", File.ReadAllText(FilePath + ".invalido"));
        Assert.AreEqual(@"D:\x", new Preferences(FilePath).GetScriptFolder("oracle"));
    }
}

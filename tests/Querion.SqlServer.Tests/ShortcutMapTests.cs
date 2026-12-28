using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Profiles;
using Querion.UI;

namespace Querion.SqlServer.Tests;

[TestClass]
public sealed class ShortcutMapTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "querion-teste-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Limpa()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void Os_padroes_sao_validos_e_nao_se_repetem()
    {
        var actions = Create().List([]).Where(a => a.Standard != Keys.None).ToList();
        foreach (var action in actions)
        {
            Assert.IsNull(ShortcutMap.FindProblem(action, action.Standard), action.Title);
            Assert.AreEqual(action.Standard, ShortcutMap.Parse(ShortcutMap.Format(action.Standard)));
        }

        Assert.HasCount(actions.Count, actions.Select(a => a.Standard).Distinct());
    }

    [TestMethod]
    [DataRow(Keys.A)]
    [DataRow(Keys.Shift | Keys.A)]
    [DataRow(Keys.Enter)]
    [DataRow(Keys.Escape)]
    [DataRow(Keys.Control | Keys.C)]
    [DataRow(Keys.Control | Keys.Shift | Keys.C)]
    [DataRow(Keys.Control | Keys.Left)]
    [DataRow(Keys.Control | Keys.Alt | Keys.Q)]
    [DataRow(Keys.Alt | Keys.F4)]
    [DataRow(Keys.Control | Keys.ControlKey)]
    public void Recusa_teclas_que_ja_tem_uso(Keys keys)
    {
        var run = Create().List([]).Single(a => a.Id == ShortcutMap.Run);
        Assert.IsNotNull(ShortcutMap.FindProblem(run, keys));
    }

    [TestMethod]
    public void Guarda_a_troca_e_a_tecla_de_um_script()
    {
        var map = Create();
        Change(map, ["Pedidos"], (ShortcutMap.Run, Keys.Control | Keys.R), (map.IdOfScript("Pedidos"), Keys.F5));

        var read = Create();
        Assert.AreEqual(ShortcutMap.Run, read.Find(Keys.Control | Keys.R));
        Assert.AreEqual("Pedidos", read.ScriptOf(read.Find(Keys.F5)!));
        Assert.AreEqual(ShortcutMap.RunAgain, read.Find(Keys.Control | Keys.Enter));

        // Os scripts de outro banco são outros. As teclas do programa são as mesmas.
        var other = Create("oracle");
        Assert.IsNull(other.Find(Keys.F5));
        Assert.AreEqual(ShortcutMap.Run, other.Find(Keys.Control | Keys.R));

        read.MoveScript("Pedidos", "Pedidos do dia");
        Assert.AreEqual("Pedidos do dia", read.ScriptOf(Create().Find(Keys.F5)!));
        read.MoveScript("Pedidos do dia", null);
        Assert.IsNull(Create().Find(Keys.F5));
        Assert.AreEqual(ShortcutMap.Run, Create().Find(Keys.Control | Keys.R));
    }

    [TestMethod]
    public void Um_arquivo_mexido_a_mao_nao_tira_as_teclas_do_editor()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "preferencias.json"), """{"atalhos":{"executar":"Ctrl+C","parar":"Ctrl+Banana","tabelas":7,"nada":"F6"}}""");
        var map = Create();
        Assert.IsNull(map.Find(Keys.Control | Keys.C));
        Assert.IsNull(map.Find(Keys.F6));
        Assert.AreEqual(ShortcutMap.Tables, map.Find(Keys.F8));
        Assert.AreEqual(ShortcutMap.RunAgain, map.Find(Keys.Control | Keys.Enter));
    }

    private static void Change(ShortcutMap map, string[] scripts, params (string Id, Keys Keys)[] changes)
    {
        var chosen = map.List(scripts).ToDictionary(a => a, a => map.KeysOf(a.Id));
        foreach (var (id, keys) in changes) chosen[chosen.Keys.Single(a => a.Id == id)] = keys;
        map.Save(chosen);
    }

    private ShortcutMap Create(string product = "sqlserver") => new(new Preferences(Path.Combine(folder, "preferencias.json")), product);
}

using System;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Tests.Execution;
using Querion.Tests.Screens;
using Querion.UI;

namespace Querion.SqlServer.Tests;

/// <summary>Árvore de tabelas, scripts salvos e atalhos, com um banco de mentira.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SidePanelTests
{
    private static readonly float[] Zooms = [1F, 1.5F];

    private readonly FakeDatabase database = new();

    [TestInitialize]
    public void Prepara() => database.Execute = (sql, _) => Task.FromResult(Answer(sql));

    [TestMethod]
    public void A_arvore_comeca_fechada_e_so_le_o_que_o_usuario_abre()
    {
        foreach (var zoom in Zooms)
        {
            database.Sent.Clear();
            database.Connections.Clear();
            ScreenTest.Run(database, async screen =>
            {
                screen.Press(Keys.F8);
                Assert.IsFalse(screen.IsShown<SidePanel>(), "Sem conexão não há o que mostrar.");
                await screen.ConnectAsync("servidor-exemplo", "vendas");
                Assert.IsFalse(screen.IsShown<SidePanel>());
                Assert.HasCount(1, database.Connections);
                Assert.IsEmpty(database.Sent);

                screen.Button("Tabelas").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
                CollectionAssert.AreEqual(new[] { "[LISTA Tables Vendas]" }, database.Sent);
                Assert.HasCount(2, database.Connections);

                screen.Node("Vendas/Tabelas/dbo.Pedidos")!.Expand();
                await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos/Colunas/Cliente") is not null);
                Assert.AreEqual("[LISTA Columns Pedidos]", database.Sent.Last());
                screen.Node("Vendas/Tabelas/dbo.Pedidos")!.TreeView!.SelectedNode = screen.Node("Vendas/Tabelas/dbo.Pedidos");
                await screen.CaptureAsync(Name("20-tabelas", zoom));

                screen.Press(Keys.F8);
                Assert.IsFalse(screen.IsShown<SidePanel>());
                Assert.AreSame(screen.Editor, screen.Focused);
            }, zoom);
        }
    }

    [TestMethod]
    public void Enter_mostra_as_primeiras_linhas_sem_perder_o_que_esta_escrito()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            await OpenTablesAsync(screen);
            await ShowRowsAsync(screen, "dbo.Pedidos");
            Assert.AreEqual("SELECT TOP 1000 *\r\nFROM [dbo].[Pedidos]", screen.Editor.Text);
            Assert.AreEqual("servidor-exemplo · vendas (atual)", screen.TabTitles);

            // O usuário não mexeu no texto: a mesma aba serve para a próxima tabela.
            await ShowRowsAsync(screen, "dbo.Itens");
            Assert.AreEqual("SELECT TOP 1000 *\r\nFROM [dbo].[Itens]", screen.Editor.Text);
            Assert.AreEqual("servidor-exemplo · vendas (atual)", screen.TabTitles);

            screen.Editor.Text = "SELECT 'meu texto'";
            await ShowRowsAsync(screen, "dbo.Pedidos");
            Assert.AreEqual("servidor-exemplo · vendas, servidor-exemplo · vendas (2) (atual)", screen.TabTitles);
            screen.Press(Keys.Control | Keys.Tab);
            Assert.AreEqual("SELECT 'meu texto'", screen.Editor.Text);

            // As duas abas usam a mesma árvore, que tem a sua própria conexão.
            Assert.HasCount(3, database.Connections);
            Assert.AreEqual(1, database.Sent.Count(sql => sql == "[LISTA Tables Vendas]"));

            screen.Press(Keys.Control | Keys.W);
            screen.Press(Keys.Control | Keys.W);
            Assert.IsFalse(screen.IsShown<SidePanel>());
            await ScreenTest.WaitAsync(() => database.Connections.TrueForAll(c => c.State == ConnectionState.Closed));
        });
    }

    [TestMethod]
    public void Ver_uma_tabela_nao_mexe_na_alteracao_pendente()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            await screen.ExecuteAsync("UPDATE Pedidos SET Valor = 1 WHERE Id = 1");
            Assert.IsTrue(screen.Tab.IsPending);
            await OpenTablesAsync(screen);
            await screen.CaptureAsync("21-tabelas-com-pendencia");
            await ShowRowsAsync(screen, "dbo.Itens");
            Assert.IsFalse(screen.Tab.IsPending);
            screen.Press(Keys.Control | Keys.Tab);
            Assert.IsTrue(screen.Tab.IsPending);
            Assert.IsFalse(database.Sent.Contains("[GRAVA]") || database.Sent.Contains("[DESFAZ]"));
            screen.Button("Desfazer").PerformClick();
            await ScreenTest.WaitAsync(() => !screen.Tab.IsPending);
        });
    }

    [TestMethod]
    public void O_filtro_procura_em_todas_e_a_lista_enorme_nao_trava()
    {
        database.Execute = (sql, _) => Task.FromResult(sql.StartsWith("[LISTA Tables", StringComparison.Ordinal)
            ? Rows(Enumerable.Range(1, 20_000).Select(i => new[] { "dbo", $"Tabela{i:00000}", "", $"{i}" }).ToArray())
            : Answer(sql));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            screen.Press(Keys.F8);
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Tabela00001") is not null, seconds: 5);
            var folder = screen.Node("Vendas/Tabelas")!;
            Assert.AreEqual(2001, folder.Nodes.Count);
            StringAssert.StartsWith(folder.LastNode!.Text, "Há mais 18");

            screen.FindInWindow<TextBox>("Filtrar tabelas").Text = "A1999";
            await ScreenTest.WaitAsync(() => folder.Nodes.Count == 10, seconds: 5);
            screen.FindInWindow<TextBox>("Filtrar tabelas").Text = "nada disso";
            await ScreenTest.WaitAsync(() => folder.Nodes.Count == 1, seconds: 5);
            Assert.AreEqual("(nada com esse nome)", folder.Nodes[0].Text);
            Assert.IsTrue(folder.IsExpanded);
            Assert.AreEqual(1, database.Sent.Count(sql => sql.StartsWith("[LISTA", StringComparison.Ordinal)));
        });
    }

    [TestMethod]
    public void O_erro_aparece_na_pasta_e_F5_tenta_de_novo()
    {
        var fails = true;
        database.Execute = (sql, _) => fails && sql.StartsWith("[LISTA", StringComparison.Ordinal)
            ? throw new InvalidOperationException("Sem permissão.")
            : Task.FromResult(Answer(sql));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            screen.Press(Keys.F8);
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/Erro de teste") is not null);
            StringAssert.Contains(screen.Node("Vendas/Tabelas/Erro de teste")!.ToolTipText, "Sem permissão.");

            fails = false;
            var folder = screen.Node("Vendas/Tabelas")!;
            folder.TreeView!.SelectedNode = folder;
            screen.Press(Keys.F5);
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
        });
    }

    [TestMethod]
    public void O_codigo_de_uma_procedure_abre_sem_executar()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            screen.Press(Keys.F8);
            screen.Node("Vendas/Procedures")!.Expand();
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Procedures/dbo.FecharPedido") is not null);
            var procedure = screen.Node("Vendas/Procedures/dbo.FecharPedido")!;
            procedure.TreeView!.SelectedNode = procedure;
            screen.Press(Keys.Enter);
            await ScreenTest.WaitAsync(() => screen.Editor.Text.Length > 0);
            Assert.AreEqual("CREATE PROCEDURE dbo.FecharPedido AS SELECT 1", screen.Editor.Text);
            Assert.AreEqual("[CODIGO FecharPedido]", database.Sent.Last());
        });
    }

    [TestMethod]
    public void Salva_abre_e_exclui_um_script()
    {
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo", "vendas");
                screen.Editor.Text = "SELECT *\r\nFROM Pedidos";
                await SaveAsync(screen, "Pedidos do dia", Name("22-salvar-script", zoom));
                var file = Path.Combine(screen.UserFolder, "scripts", "sqlserver", "Pedidos do dia.sql");
                Assert.AreEqual("SELECT *\r\nFROM Pedidos", File.ReadAllText(file));

                // Agora o nome já é conhecido, e Ctrl+S não pergunta mais.
                screen.Editor.Text = "SELECT Id\r\nFROM Pedidos";
                screen.Press(Keys.Control | Keys.S);
                await ScreenTest.WaitAsync(() => File.ReadAllText(file) == "SELECT Id\r\nFROM Pedidos");

                // Outro texto com o mesmo nome só entra se o usuário concordar.
                screen.Press(Keys.Control | Keys.T);
                screen.Editor.Text = "SELECT 2";
                await SaveAsync(screen, "pedidos do dia");
                await screen.AnswerAsync("Manter o que existe", Name("23-script-com-o-mesmo-nome", zoom));
                Assert.AreEqual("SELECT Id\r\nFROM Pedidos", File.ReadAllText(file));
                await SaveAsync(screen, "Total");

                screen.Press(Keys.F9);
                var list = screen.FindInWindow<PairList>("Scripts salvos");
                await ScreenTest.WaitAsync(() => list.Items.Count == 2);
                await screen.CaptureAsync(Name("24-scripts", zoom));
                Assert.AreEqual("Pedidos do dia", list.Current);
                screen.Press(Keys.Enter);
                await ScreenTest.WaitAsync(() => screen.Editor.Text == "SELECT Id\r\nFROM Pedidos");
                StringAssert.Contains(screen.TabTitles, "(3) (atual)");
                Assert.AreEqual("Script aberto: Pedidos do dia", screen.Footer.Status);
                Assert.IsEmpty(database.Sent, "Abrir um script não pode executar nada.");

                list.Focus();
                screen.Post(() => screen.Press(Keys.Delete));
                await screen.AnswerAsync("Manter");
                Assert.IsTrue(File.Exists(file));
                screen.Post(() => screen.Press(Keys.Delete));
                await screen.AnswerAsync("Excluir");
                await ScreenTest.WaitAsync(() => list.Items.Count == 1);
                Assert.IsFalse(File.Exists(file));
            }, zoom);
        }
    }

    [TestMethod]
    public void Troca_uma_tecla_e_liga_outra_a_um_script()
    {
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo", "vendas");
                screen.Editor.Text = "SELECT 'do script'";
                await SaveAsync(screen, "Pedidos do dia");

                // Em uma tela pequena com zoom, o botão da barra não cabe. O do painel está sempre lá.
                screen.Press(Keys.F9);
                screen.FindInWindow<Button>("Atalhos…").PerformClick();
                await ScreenTest.WaitAsync(() => ScreenTest.Window<ShortcutsDialog>() is { Visible: true });
                var dialog = ScreenTest.Window<ShortcutsDialog>()!;
                var list = ScreenTest.FindIn<PairList>(dialog, "Atalhos");
                Assert.AreEqual("Executar", list.Current);
                ScreenTest.Press(list, Keys.F6);
                list.SelectedIndex = list.Items.Count - 1;
                Assert.AreEqual("Abrir o script “Pedidos do dia”", list.Current);
                ScreenTest.Press(list, Keys.F6);
                await screen.CaptureAsync(Name("25-atalho-repetido", zoom), dialog);
                ScreenTest.Press(list, Keys.Control | Keys.D1);
                await screen.CaptureAsync(Name("26-atalhos", zoom), dialog);
                ScreenTest.FindIn<Button>(dialog, "Salvar").PerformClick();
                await ScreenTest.WaitAsync(() => ScreenTest.Window<ShortcutsDialog>() is null);
                screen.Press(Keys.F9);

                screen.Editor.Text = "SELECT 1";
                screen.Press(Keys.F5);
                Assert.IsTrue(screen.Button("Executar").Enabled);
                Assert.IsEmpty(database.Sent);
                screen.Press(Keys.F6);
                await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
                Assert.AreEqual("SELECT 1", database.Sent.Single());
                screen.Press(Keys.Control | Keys.D1);
                await ScreenTest.WaitAsync(() => screen.Editor.Text == "SELECT 'do script'");
                Assert.HasCount(1, database.Sent);
                database.Sent.Clear();
            }, zoom);
        }
    }

    [TestMethod]
    public void Em_uma_janela_estreita_os_botoes_somem_e_as_teclas_continuam()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            screen.SetClientSize(1000, 600);
            Assert.IsTrue(screen.Button("Atalhos").Visible);
            screen.Button("Atalhos").PerformClick();
            await ScreenTest.WaitAsync(() => ScreenTest.Window<ShortcutsDialog>() is { Visible: true });
            ScreenTest.Window<ShortcutsDialog>()!.Close();
            screen.SetClientSize(640, 420);
            Assert.IsFalse(screen.Button("Atalhos").Visible);
            await OpenTablesAsync(screen);
            await screen.CaptureAsync("27-janela-estreita");
            Assert.IsTrue(screen.Button("Executar").Visible);

            // O painel sempre dá para fechar com o mouse.
            screen.FindInWindow<Button>("Fechar o painel").PerformClick();
            Assert.IsFalse(screen.IsShown<SidePanel>());
        });
    }

    private static async Task OpenTablesAsync(ScreenTest screen)
    {
        screen.Press(Keys.F8);
        await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
    }

    private static async Task ShowRowsAsync(ScreenTest screen, string table)
    {
        var node = screen.Node("Vendas/Tabelas/" + table)!;
        node.TreeView!.SelectedNode = node;
        node.TreeView.Focus();
        screen.Press(Keys.Enter);
        await ScreenTest.WaitAsync(() => screen.Editor.Text.EndsWith($"[{table.Split('.')[1]}]", StringComparison.Ordinal));
        await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
    }

    private static async Task SaveAsync(ScreenTest screen, string name, string? capture = null)
    {
        screen.Post(() => screen.Press(Keys.Control | Keys.S));
        await ScreenTest.WaitAsync(() => ScreenTest.Window<NameDialog>() is { Visible: true });
        var dialog = ScreenTest.Window<NameDialog>()!;
        var accept = ScreenTest.FindIn<Button>(dialog, "Salvar");
        var box = ScreenTest.FindIn<TextBox>(dialog, "Nome");
        Assert.IsFalse(accept.Enabled);
        box.Text = "a/b";
        Assert.IsFalse(accept.Enabled);
        box.Text = name;
        if (capture is not null) await screen.CaptureAsync(capture, dialog);
        accept.PerformClick();
        await ScreenTest.WaitAsync(() => ScreenTest.Window<NameDialog>() is null);
        await ScreenTest.WaitAsync(() => ScreenTest.Dialog is { Visible: true } || screen.Footer.Status == "Script salvo: " + name);
    }

    internal static DbDataReader Answer(string sql) => sql switch
    {
        "[LISTA Tables Vendas]" => Rows(["dbo", "Clientes", "", "1"], ["dbo", "Itens", "", "2"], ["dbo", "Pedidos", "", "3"], ["fiscal", "Notas", "", "4"]),
        "[LISTA Columns Pedidos]" => Rows(
            ["", "Id", "PK, int, identity, não nulo", ""], ["", "Cliente", "varchar(100), não nulo", ""], ["", "Valor", "decimal(10,2), nulo", ""]),
        "[LISTA Procedures Vendas]" => Rows(["dbo", "FecharPedido", "", "9"]),
        "[CODIGO FecharPedido]" => FakeDatabase.Table(1, "CREATE PROCEDURE dbo.FecharPedido AS SELECT 1"),
        _ when sql.StartsWith("UPDATE", StringComparison.Ordinal) => FakeReader.Change(1),
        _ => FakeDatabase.Table(3),
    };

    private static DbDataReader Rows(params string[][] rows)
    {
        var table = new DataTable();
        foreach (var name in new[] { "esquema", "nome", "complemento", "numero" }) table.Columns.Add(name, typeof(string));
        foreach (var row in rows) table.Rows.Add(row);
        return table.CreateDataReader();
    }

    private static string Name(string name, float zoom) => zoom == 1 ? name : $"{name}-{zoom * 100:0}";
}

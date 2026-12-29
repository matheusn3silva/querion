using System;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Tests.Execution;
using Querion.Tests.Screens;
using Querion.UI;

namespace Querion.SqlServer.Tests;

/// <summary>Criar, mudar e apagar tabelas, código e bancos, na tela, com um banco de mentira.</summary>
[TestClass]
[DoNotParallelize]
public sealed class StructureScreenTests
{
    private const string Procedure =
        "CREATE PROCEDURE dbo.FecharMes\r\n    @Mes int\r\nAS\r\nBEGIN\r\n    UPDATE Pedidos SET Fechado = 1 WHERE Mes = @Mes;\r\nEND";

    private static readonly float[] Zooms = [1F, 1.5F];

    private readonly FakeDatabase database = new() { Databases = ["Compras", "Vendas"] };

    [TestInitialize]
    public void Prepara() => database.Execute = (sql, _) =>
    {
        if (sql == "DROP DATABASE Compras") database.Databases = ["Vendas"];
        return Task.FromResult(Answer(sql));
    };

    [TestMethod]
    public void Uma_procedure_nova_espera_a_confirmacao()
    {
        foreach (var zoom in Zooms)
        {
            database.Sent.Clear();
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo");
                await screen.ExecuteAsync(Procedure);
                await screen.CaptureAsync(Name("28-criar-procedure", zoom));
                Assert.IsNull(ScreenTest.Dialog);
                Assert.AreEqual("CREATE PROCEDURE dbo.FecharMes em Vendas (servidor-exemplo)", screen.Band.Title);
                Assert.AreEqual("Executado, e ainda não gravado: CREATE PROCEDURE dbo.FecharMes", screen.Messages.Title);
                Assert.IsFalse(database.Sent.Contains("[GRAVA]"));

                screen.Button("Confirmar").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
                Assert.AreEqual("Gravado: CREATE PROCEDURE dbo.FecharMes", screen.Messages.Title);
                Assert.IsTrue(database.Sent.Contains("[GRAVA]"));
            }, zoom);
        }
    }

    [TestMethod]
    public void Apagar_uma_tabela_avisa_antes_e_ainda_da_para_desfazer()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAndAnswerAsync("DROP TABLE dbo.Pedidos", "Voltar ao editor", "29-apagar-tabela");
            Assert.IsEmpty(database.Sent);

            await screen.ExecuteAndAnswerAsync("DROP TABLE dbo.Pedidos", "Executar mesmo assim");
            Assert.AreEqual("DROP TABLE dbo.Pedidos em Vendas (servidor-exemplo)", screen.Band.Title);
            screen.Button("Desfazer").PerformClick();
            await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
            Assert.AreEqual("Alteração desfeita", screen.Messages.Title);
            Assert.IsFalse(database.Sent.Contains("[GRAVA]"));

            await screen.ExecuteAndAnswerAsync("ALTER TABLE Pedidos DROP COLUMN Valor\r\nTRUNCATE TABLE Itens", "Voltar ao editor", "30-apagar-coluna-e-linhas");
        });
    }

    [TestMethod]
    public void Apagar_um_banco_exige_o_nome_por_escrito()
    {
        foreach (var zoom in Zooms)
        {
            database.Sent.Clear();
            database.Databases = ["Compras", "Vendas"];
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo");
                screen.Editor.Text = "DROP DATABASE Compras";
                screen.Press(Keys.F5);
                await ScreenTest.WaitAsync(() => ScreenTest.Dialog is { Visible: true });
                var dialog = ScreenTest.Dialog!;
                var field = ScreenTest.FindIn<TextBox>(dialog, "Confirmação por escrito");
                var run = ScreenTest.FindIn<Button>(dialog, "Executar sem poder desfazer");
                Assert.AreEqual("DROP DATABASE não pode ser desfeito", dialog.Title);
                Assert.AreSame<object>(field, dialog.ActiveControl);
                Assert.IsFalse(run.Enabled);

                // Enter com o campo errado volta ao editor.
                field.Text = "Compra";
                Assert.IsFalse(run.Enabled);
                Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
                field.Text = "compras ";
                Assert.IsTrue(run.Enabled);
                Assert.AreSame<object>(run, dialog.AcceptButton);
                await screen.CaptureAsync(Name("31-apagar-banco", zoom), dialog);
                Assert.IsEmpty(database.Sent);

                await screen.AnswerAsync("Executar sem poder desfazer");
                await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
                await screen.CaptureAsync(Name("32-banco-apagado", zoom));
                Assert.AreEqual("Executado: DROP DATABASE Compras", screen.Messages.Title);
                Assert.IsFalse(screen.Tab.IsPending);
                CollectionAssert.AreEqual(new[] { "[NA HORA]", "DROP DATABASE Compras", "[DESFAZ]" }, database.Sent);
                CollectionAssert.AreEqual(new[] { "Vendas" }, screen.Find<ComboBox>("Banco").Items);
            }, zoom);
        }
    }

    [TestMethod]
    public void Varios_comandos_sem_volta_aparecem_em_uma_lista()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            const string script = "ALTER DATABASE Compras SET SINGLE_USER WITH ROLLBACK IMMEDIATE\r\nDROP DATABASE Compras";
            screen.Editor.Text = script;
            screen.Press(Keys.F5);
            await screen.AnswerAsync("Voltar ao editor", "33-varios-sem-volta");
            await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);

            await screen.ExecuteAsync(script + "\r\nDELETE Pedidos WHERE Id = 1");
            await screen.CaptureAsync("34-nao-se-mistura");
            Assert.AreEqual("ALTER DATABASE não pode ir junto com DELETE", screen.Messages.Title);
            Assert.AreEqual(3, screen.Editor.ErrorLine);
            Assert.IsEmpty(database.Sent);
        });
    }

    [TestMethod]
    public void O_servidor_recusa_a_transacao_e_o_usuario_escolhe()
    {
        ScreenTest.Run(database, async screen =>
        {
            const string script = "CREATE INDEX IX_Cliente ON Pedidos (Cliente) WITH (ONLINE = ON, RESUMABLE = ON)";
            database.ErrorKind = DatabaseErrorKind.RefusesTransaction;
            database.Execute = (sql, _) => database.Sent.Contains("[NA HORA]")
                ? Task.FromResult(Answer(sql))
                : throw new InvalidOperationException("Não pode ser usado em uma transação");
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync(script);
            await screen.CaptureAsync("35-sem-transacao");
            CollectionAssert.AreEqual(new[] { "[ABRE]", script, "[DESFAZ]" }, database.Sent);

            // Desistir no aviso não executa nada.
            screen.Post(screen.Button("Executar sem poder desfazer").PerformClick);
            await screen.AnswerAsync("Voltar ao editor", "36-aviso-sem-transacao");
            await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
            Assert.HasCount(3, database.Sent);

            screen.Editor.Text = script;
            await screen.ExecuteAsync(script);
            database.Sent.Clear();
            screen.Post(screen.Button("Executar sem poder desfazer").PerformClick);
            await screen.AnswerAsync("Executar sem poder desfazer");
            await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
            CollectionAssert.AreEqual(new[] { "[NA HORA]", script, "[DESFAZ]" }, database.Sent);
            Assert.AreEqual("Executado: CREATE INDEX IX_Cliente", screen.Messages.Title);
        });
    }

    [TestMethod]
    public void A_arvore_acompanha_o_que_o_script_mudou()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Button("Tabelas").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
            database.Sent.Clear();

            await screen.ExecuteAsync("CREATE TABLE dbo.Nova (Id int)");
            Assert.IsFalse(database.Sent.Contains("[LISTA Tables Vendas]"), "Ainda não foi gravado.");
            screen.Button("Confirmar").PerformClick();
            await ScreenTest.WaitAsync(() => database.Sent.Contains("[LISTA Tables Vendas]"));
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);

            // A conexão da árvore não pode impedir que o banco seja apagado.
            var tree = database.Connections[1];
            database.Databases = ["Vendas"];
            await screen.ExecuteAndAnswerAsync("ALTER DATABASE Compras SET OFFLINE", "Executar sem poder desfazer");
            await ScreenTest.WaitAsync(() => screen.Node("Compras") is null);
            Assert.AreEqual(System.Data.ConnectionState.Closed, tree.State);
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
        });
    }

    [TestMethod]
    public void O_menu_da_arvore_escreve_um_modelo_e_nao_executa()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Button("Tabelas").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Node("Vendas/Tabelas/dbo.Pedidos") is not null);
            database.Sent.Clear();
            var node = screen.Node("Vendas/Procedures")!;
            var tree = node.TreeView!;
            tree.SelectedNode = node;
            tree.ContextMenuStrip!.Show(tree, node.Bounds.Location);
            await screen.CaptureMenuAsync("37-menu-da-arvore", tree.ContextMenuStrip);
            CollectionAssert.AreEqual(
                new[] { "Nova procedure", "", "Atualizar" }, tree.ContextMenuStrip.Items.Cast<ToolStripItem>().Select(item => item.Text ?? "").ToArray());
            tree.ContextMenuStrip.Items[0].PerformClick();
            Assert.AreEqual("[MODELO Procedure Vendas]", screen.Editor.Text);
            Assert.IsEmpty(database.Sent);
        });
    }

    private static DbDataReader Answer(string sql) => sql.Contains("[LISTA Tables") ? SidePanelTests.Answer(sql) : FakeReader.Change(-1);

    private static string Name(string name, float zoom) => zoom == 1 ? name : name + "-150";
}

using System;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Profiles;
using Querion.Core.Tests.Execution;
using Querion.Tests.Screens;
using Querion.UI;

namespace Querion.SqlServer.Tests;

/// <summary>Telas com um banco de mentira. Rodam em qualquer Windows.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ScreenTests
{
    private readonly FakeDatabase database = new();

    /// <summary>Roda o mesmo teste em 100% e em 150%, com uma captura de cada.</summary>
    private static readonly float[] Zooms = [1F, 1.5F];

    [TestMethod]
    public void Aviso_de_certificado_tem_Cancelar_como_padrao()
    {
        foreach (var zoom in Zooms)
        {
            using var server = new FakeSqlServer();
            ScreenTest.Run(new SqlServerProvider(), async screen =>
            {
                await screen.CaptureAsync(Name("1-conexao", zoom));
                Assert.IsFalse(screen.Find<TextBox>("Mensagem original").Visible);
                screen.Find<TextBox>("Servidor").Text = server.Address;
                screen.Find<RadioButton>("Usuário do SQL Server").Checked = true;
                screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
                screen.Find<TextBox>("Senha").Text = "senha-de-teste";
                screen.Button("Conectar").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Notice.Visible);
                await screen.CaptureAsync(Name("2-aviso-de-certificado", zoom));

                var cancel = screen.Tab.Connection!.EnterButton;
                Assert.AreSame<object>(cancel, screen.Focused);
                Assert.AreSame<object>(cancel, screen.Tab.Connection.EscapeButton);
                Assert.IsFalse(screen.Find<TextBox>("Servidor").Enabled);
                Assert.AreEqual(0, server.Logins);

                cancel.PerformClick();
                Assert.IsFalse(screen.Notice.Visible);
                Assert.IsTrue(screen.Button("Conectar").Visible);
                Assert.IsFalse(screen.HasQuery);
                Assert.AreEqual(0, server.Logins);
            }, zoom);
        }
    }

    [TestMethod]
    public void Mostra_o_resultado_com_NULL_diferente_de_vazio()
    {
        database.Execute = (_, _) => Task.FromResult(CreateOrders(50));
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo");
                await screen.ExecuteAsync(
                    "-- Pedidos em aberto\r\nSELECT TOP 50 Id, Cliente, Valor\r\nFROM Pedidos\r\nWHERE Status = 'ABERTO'\r\n  AND Valor > 100\r\nORDER BY Valor DESC");
                await screen.CaptureAsync(Name("3-resultado", zoom));

                Assert.AreEqual(50, screen.Grid.RowCount);
                Assert.AreEqual("NULL", screen.Grid[4, 0].FormattedValue);
                Assert.AreEqual("", screen.Grid[4, 1].FormattedValue);
                StringAssert.Contains(screen.Footer.Text, "servidor-exemplo");
                StringAssert.StartsWith(screen.Footer.Status, "50 linhas · ");
            }, zoom);
        }
    }

    [TestMethod]
    public void Avisa_quando_para_no_limite()
    {
        database.Execute = (_, _) => Task.FromResult(CreateOrders(5000));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT * FROM Pedidos\r\nGO\r\nSELECT * FROM Pedidos");
            await screen.CaptureAsync("4-limite-e-dois-resultados");

            Assert.AreEqual(1000, screen.Grid.RowCount);
            Assert.IsTrue(screen.Find<RichText>($"Mostrando as primeiras {1000.ToString("N0", CultureInfo.CurrentCulture)} linhas. Há mais no servidor.").Visible);
            Assert.AreEqual("Resultado 1 de 2", screen.Find<ComboBox>("Resultado mostrado").Text);
        });
    }

    [TestMethod]
    public void Resultado_que_chega_no_meio_do_desenho_nao_atrapalha()
    {
        var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        database.Execute = async (sql, _) =>
        {
            if (sql.Contains("Itens")) await second.Task;
            return CreateOrders(5);
        };
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Find<ComboBox>("Resultado mostrado").SelectedIndexChanged += (_, _) =>
            {
                // A tela está desenhando o primeiro resultado. Dá tempo para o segundo chegar.
                if (second.TrySetResult(true)) Thread.Sleep(200);
            };
            await screen.ExecuteAsync("SELECT * FROM Pedidos\r\nGO\r\nSELECT * FROM Itens");

            Assert.AreEqual("Resultado 1 de 2", screen.Find<ComboBox>("Resultado mostrado").Text);
        });
    }

    [TestMethod]
    public void Bloqueia_estrutura_e_leva_ate_a_linha()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT 1\r\nDROP TABLE Pedidos");
            await screen.CaptureAsync("5-comando-bloqueado");

            Assert.AreEqual("DROP TABLE está bloqueado no Querion", screen.Messages.Title);
            Assert.AreEqual(2, screen.Editor.ErrorLine);
            Assert.AreEqual("Não executado", screen.Footer.Status);
            Assert.IsEmpty(database.Sent);

            screen.Button("Ir para a linha 2").PerformClick();
            Assert.AreSame(screen.Editor, screen.Focused);
            screen.Type("X");
            Assert.AreEqual("SELECT 1\r\nXDROP TABLE Pedidos", screen.Editor.Text);
            Assert.IsNull(screen.Editor.ErrorLine);
        });
    }

    [TestMethod]
    public void Mostra_o_erro_do_banco_em_partes()
    {
        database.Execute = (_, _) => throw new InvalidOperationException("Texto original do banco");
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT *\r\nFROM Produtoss");
            await screen.CaptureAsync("6-erro");

            Assert.AreEqual("Erro de teste", screen.Messages.Title);
            Assert.AreEqual("O que fazer", screen.Messages.Advice);
            Assert.AreEqual("Texto original do banco", screen.Messages.Body);
            Assert.AreEqual(2, screen.Editor.ErrorLine);
            StringAssert.StartsWith(screen.Footer.Status, "Falhou");
        });
    }

    [TestMethod]
    public void A_tela_responde_e_mostra_as_primeiras_linhas_durante_a_consulta()
    {
        database.Execute = (_, token) => Task.FromResult<DbDataReader>(new FakeReader(CreateOrders(3), endless: token));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Editor.Text = "SELECT * FROM Pedidos";
            screen.Button("Executar").PerformClick();

            await ScreenTest.WaitAsync(() => screen.Grid.RowCount == 3);
            Assert.IsTrue(screen.Button("Parar").Enabled);
            await screen.CaptureAsync("7-executando");

            screen.Press(Keys.Escape);
            await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled, seconds: 2);
            Assert.AreEqual("Consulta cancelada", screen.Messages.Title);
            Assert.AreEqual(3, screen.Grid.RowCount);
        });
    }

    [TestMethod]
    public void Cinco_abas_com_tres_usuarios_nao_se_misturam()
    {
        database.ExecuteOn = (connection, _) => FakeDatabase.Table(1, connection.Settings.User ?? "Windows");
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "vendas");
            screen.Press(Keys.Control | Keys.T);
            screen.Press(Keys.Control | Keys.Shift | Keys.T);
            await screen.ConnectAsync("servidor-exemplo", "fiscal");
            screen.Press(Keys.Control | Keys.T);
            screen.Press(Keys.Control | Keys.Shift | Keys.T);
            await screen.ConnectAsync("servidor-exemplo");
            Assert.AreEqual(
                "servidor-exemplo · vendas, servidor-exemplo · vendas (2), servidor-exemplo · fiscal, servidor-exemplo · fiscal (2), "
                    + "servidor-exemplo · Windows (atual)",
                screen.TabTitles);

            string[] users = ["vendas", "vendas", "fiscal", "fiscal", "Windows"];
            for (var round = 0; round < 2; round++)
            {
                foreach (var user in users)
                {
                    screen.Press(Keys.Control | Keys.Tab);
                    await screen.ExecuteAsync("SELECT SUSER_NAME()");
                    Assert.AreEqual(user, screen.Grid[0, 0].FormattedValue);
                    if (user != "Windows") StringAssert.Contains(screen.Footer.Text, user);
                }
            }

            // Cada aba tem a sua conexão, e uma aba nova só conecta ao executar.
            Assert.HasCount(5, database.Connections);
            screen.SetClientSize(700, 500);
            await screen.CaptureAsync("8-abas-que-nao-cabem");

            for (var i = 0; i < 5; i++) screen.Press(Keys.Control | Keys.W);
            Assert.AreEqual("Nova conexão (atual)", screen.TabTitles);
            await ScreenTest.WaitAsync(() => database.Connections.TrueForAll(c => c.State == ConnectionState.Closed));
        });
    }

    [TestMethod]
    public void Salva_a_conexao_e_usa_a_senha_salva()
    {
        ScreenTest.Run(database, async screen =>
        {
            screen.Find<CheckBox>("Salvar esta conexão").Checked = true;
            screen.Find<TextBox>("Nome").Text = "Cliente A";
            screen.Find<ColorPicker>("Cor").Selected = ConnectionColor.Green;
            screen.Find<CheckBox>("Salvar a senha neste computador").Checked = true;
            screen.Find<RadioButton>("Usuário do SQL Server").Checked = true;
            screen.Find<TextBox>("Usuário").Text = "leitura";
            await screen.CaptureAsync("9-salvar-conexao");
            await screen.ConnectAsync("servidor-exemplo", "leitura");
            Assert.AreEqual("Cliente A · leitura (atual)", screen.TabTitles);

            screen.Store.Save(new SavedConnection("b", "Cliente B", "servidor-exemplo-2", null, null, ConnectionColor.Purple, null));
            screen.Press(Keys.Control | Keys.Shift | Keys.T);
            screen.Find<SavedConnectionList>("Conexões salvas").SelectedIndex = 0;
            await screen.CaptureAsync("10-conexoes-salvas");
            Assert.AreEqual("servidor-exemplo", screen.Find<TextBox>("Servidor").Text);
            Assert.AreEqual("", screen.Find<TextBox>("Senha").Text);

            await screen.ConnectAsync();
            var password = database.Connections[1].Settings.Password!;
            Assert.AreEqual("senha-de-teste", new System.Net.NetworkCredential("", password).Password);

            // Uma aba nova não pode herdar a senha se o servidor for trocado.
            screen.Press(Keys.Control | Keys.Shift | Keys.T);
            screen.Find<SavedConnectionList>("Conexões salvas").SelectedIndex = 0;
            screen.Find<TextBox>("Servidor").Text = "outro-servidor";
            await screen.ConnectAsync();
            Assert.AreEqual(0, database.Connections[2].Settings.Password!.Length);
        });
    }

    [TestMethod]
    public void Nao_salva_nada_sem_o_usuario_pedir_nem_se_a_conexao_falhar()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo", "leitura");
            Assert.IsEmpty(screen.Store.Connections);

            database.ConnectionError = new InvalidOperationException("Texto original");
            screen.Press(Keys.Control | Keys.Shift | Keys.T);
            screen.Find<TextBox>("Servidor").Text = "servidor-exemplo";
            screen.Find<CheckBox>("Salvar esta conexão").Checked = true;
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Find<TextBox>("Mensagem original").Visible);
            await screen.CaptureAsync("11-conexao-falhou");
            Assert.IsEmpty(screen.Store.Connections);
        });
    }

    [TestMethod]
    public void O_editor_aceita_digitacao_atalhos_e_textos_enormes()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            Assert.AreSame(screen.Editor, screen.Focused);
            screen.Type("SELECT '");
            screen.Type("ação€'");
            screen.PressInEditor(Keys.Enter);
            screen.Type("FROM x");
            screen.PressInEditor(Keys.Back);
            Assert.AreEqual("SELECT 'ação€'\r\nFROM ", screen.Editor.Text);

            var builder = new System.Text.StringBuilder();
            for (var i = 0; i < 20_000; i++) builder.Append("INSERT INTO Pedidos VALUES (").Append(i).AppendLine(", 'texto')");
            screen.Editor.Text = builder.ToString();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            const int letters = 20;
            for (var i = 0; i < letters; i++)
            {
                screen.Type("x");
                screen.Editor.Update();
            }

            Console.WriteLine($"Cada letra num texto de {builder.Length:N0} caracteres: {clock.ElapsedMilliseconds / letters} ms");
            Assert.IsLessThan(200, clock.ElapsedMilliseconds / letters);
        });
    }

    [TestMethod]
    public void Alteracao_mostra_a_faixa_confere_e_grava()
    {
        const string update = "UPDATE Pedidos\r\nSET Status = 'FATURADO'\r\nWHERE Status = 'ABERTO'";
        foreach (var zoom in Zooms)
        {
            database.Execute = (sql, _) => Task.FromResult(sql.StartsWith("UPDATE", StringComparison.Ordinal) ? FakeReader.Change(12) : CreateOrders(12));
            ScreenTest.Run(database, async screen =>
            {
                await screen.ConnectAsync("servidor-exemplo");
                await screen.ExecuteAsync(update);
                await screen.CaptureAsync(Name("14-confirmar-ou-desfazer", zoom));

                Assert.IsTrue(screen.Band.Visible);
                Assert.AreEqual("12 linhas serão alteradas em Vendas (servidor-exemplo)", screen.Band.Title);
                StringAssert.StartsWith(screen.Band.Countdown, "Nada foi gravado ainda. Desfaz sozinho em ");
                Assert.AreEqual("12 linhas alteradas em Pedidos", screen.Messages.Title);
                Assert.AreSame<object>(screen.Button("Desfazer"), screen.Focused);
                Assert.IsTrue(screen.Tab.IsPending);
                Assert.IsFalse(screen.Find<ComboBox>("Banco").Enabled);
                Assert.AreEqual("▶  Executar SELECT", screen.Button("Executar").Text);
                StringAssert.StartsWith(screen.Footer.Status, "Transação aberta");

                await screen.ExecuteAsync(update);
                StringAssert.Contains(screen.Messages.Advice, "selecione só o SELECT");
                Assert.IsTrue(screen.Band.Visible);

                await screen.ExecuteAsync("SELECT * FROM Pedidos");
                await screen.CaptureAsync(Name("15-conferir-com-select", zoom));
                Assert.AreEqual(12, screen.Grid.RowCount);
                Assert.IsTrue(screen.Find<RichText>("Este resultado já inclui a alteração, que ainda não foi gravada.").Visible);
                Assert.IsFalse(database.Sent.Contains("[GRAVA]"));

                screen.Button("Confirmar 12 linhas").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
                Assert.AreEqual("12 linhas gravadas em Pedidos", screen.Messages.Title);
                Assert.IsFalse(screen.Band.Visible);
                Assert.AreEqual("[GRAVA]", database.Sent[database.Sent.Count - 1]);
                database.Sent.Clear();
            }, zoom);
        }
    }

    [TestMethod]
    public void Sem_WHERE_avisa_antes_e_o_botao_azul_volta_ao_editor()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(500));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Editor.Text = "UPDATE Produtos\r\nSET Preco = Preco * 1.10";
            screen.Press(Keys.F5);
            await ScreenTest.WaitAsync(() => ScreenTest.Dialog is { Visible: true });
            var dialog = ScreenTest.Dialog!;
            Assert.AreEqual("Este UPDATE não tem WHERE", dialog.Title);
            StringAssert.Contains(dialog.Body, "**todas as linhas** da tabela **Produtos**, no banco Vendas (servidor-exemplo)");
            Assert.AreSame(dialog.AcceptButton, dialog.CancelButton);
            Assert.AreSame<object>(dialog.AcceptButton, dialog.ActiveControl);
            await screen.AnswerAsync("Voltar ao editor", "16-update-sem-where");
            await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
            Assert.IsEmpty(database.Sent);
            Assert.IsFalse(screen.Tab.IsPending);

            await screen.ExecuteAndAnswerAsync("UPDATE Produtos\r\nSET Preco = Preco * 1.10", "Executar em todas as linhas");
            Assert.IsTrue(screen.Tab.IsPending);
            screen.Button("Desfazer").PerformClick();
            await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
            Assert.AreEqual("Alteração desfeita", screen.Messages.Title);
            Assert.AreEqual("Desfeito", screen.Footer.Status);
            Assert.IsFalse(database.Sent.Contains("[GRAVA]"));

            await screen.ExecuteAndAnswerAsync("EXEC dbo.Fechamento\r\nDELETE FROM Itens", "Voltar ao editor", "17-exec-e-delete-sem-where");
            await screen.ExecuteAndAnswerAsync("EXEC dbo.Fechamento", "Voltar ao editor", "18-exec");
        });
    }

    [TestMethod]
    public void O_prazo_desfaz_e_avisa_mesmo_em_outra_aba()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(1));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Tab.Query!.Session.ConfirmationLimit = TimeSpan.FromSeconds(1);
            await screen.ExecuteAsync("DELETE FROM Pedidos WHERE Id = 1");
            Assert.AreEqual("1 linha será alterada em Vendas (servidor-exemplo)", screen.Band.Title);
            var pending = screen.Tab;
            screen.Press(Keys.Control | Keys.T);
            Assert.AreNotSame(pending, screen.Tab);
            Assert.IsTrue(pending.IsPending);
            await ScreenTest.WaitAsync(() => !pending.IsPending, seconds: 5);
            screen.Press(Keys.Control | Keys.Tab);
            Assert.AreEqual("O prazo acabou e a alteração foi desfeita", screen.Messages.Title);
            Assert.IsFalse(database.Sent.Contains("[GRAVA]"));
        });
    }

    [TestMethod]
    public void Fechar_com_pendencia_pergunta_antes()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(12));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("DELETE FROM Pedidos WHERE Id > 10");

            screen.Post(() => screen.Press(Keys.Control | Keys.W));
            await screen.AnswerAsync("Voltar", "19-fechar-com-pendencia");
            Assert.IsTrue(screen.Tab.IsPending);

            screen.Post(screen.CloseWindow);
            await screen.AnswerAsync("Voltar");
            Assert.IsTrue(screen.Tab.IsPending);

            screen.Post(() => screen.Press(Keys.Control | Keys.W));
            await screen.AnswerAsync("Desfazer e fechar");
            await ScreenTest.WaitAsync(() => !screen.HasQuery);
            Assert.AreEqual("[DESFAZ]", database.Sent[database.Sent.Count - 1]);

            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("DELETE FROM Pedidos WHERE Id > 10");
            screen.Post(() => screen.Press(Keys.Control | Keys.W));
            await screen.AnswerAsync("Confirmar e fechar");
            await ScreenTest.WaitAsync(() => !screen.HasQuery);
            Assert.AreEqual("[GRAVA]", database.Sent[database.Sent.Count - 1]);
        });
    }

    private static string Name(string name, float zoom) => zoom == 1 ? name : $"{name}-{zoom * 100:0}";

    private static DbDataReader CreateOrders(int rows)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        table.Columns.Add("Cliente", typeof(string));
        table.Columns.Add("Status", typeof(string));
        table.Columns.Add("Valor", typeof(decimal));
        table.Columns.Add("Observacao", typeof(string));
        table.Columns.Add("CriadoEm", typeof(DateTime));
        for (var i = 0; i < rows; i++)
        {
            table.Rows.Add(
                1041 + i, "Exemplo Ltda", "ABERTO", 350.00m + i, i % 2 == 0 ? DBNull.Value : "", new DateTime(2026, 1, 1, 8, 0, 0).AddHours(i));
        }

        return table.CreateDataReader();
    }
}

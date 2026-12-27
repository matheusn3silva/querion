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
            Assert.IsTrue(screen.Text($"Mostrando as primeiras {1000.ToString("N0", CultureInfo.CurrentCulture)} linhas").Visible);
            Assert.AreEqual("Resultado 1 de 2", screen.Find<ComboBox>("Resultado mostrado").Text);
        });
    }

    [TestMethod]
    public void Bloqueia_alteracao_e_leva_ate_a_linha()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT 1\r\nDELETE FROM Pedidos");
            await screen.CaptureAsync("5-comando-bloqueado");

            StringAssert.StartsWith(screen.Messages.Title, "DELETE não é permitido");
            Assert.AreEqual(2, screen.Editor.ErrorLine);
            Assert.AreEqual("Não executado", screen.Footer.Status);
            Assert.IsEmpty(database.Sent);

            screen.Button("Ir para a linha 2").PerformClick();
            Assert.AreSame(screen.Editor, screen.Focused);
            screen.Type("X");
            Assert.AreEqual("SELECT 1\r\nXDELETE FROM Pedidos", screen.Editor.Text);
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
        database.Execute = (_, token) => Task.FromResult<DbDataReader>(new SlowReader(CreateOrders(3), token));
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

    /// <summary>Entrega as linhas e depois fica esperando, como uma consulta que não termina.</summary>
    private sealed class SlowReader(DbDataReader inner, CancellationToken execution) : DbDataReader
    {
        public override int FieldCount => inner.FieldCount;

        public override int Depth => 0;

        public override bool HasRows => true;

        public override bool IsClosed => inner.IsClosed;

        public override int RecordsAffected => -1;

        public override object this[int ordinal] => inner[ordinal];

        public override object this[string name] => inner[name];

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            if (inner.Read()) return true;
            await Task.Delay(Timeout.Infinite, execution);
            return false;
        }

        public override object GetValue(int ordinal) => inner.GetValue(ordinal);

        public override string GetName(int ordinal) => inner.GetName(ordinal);

        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);

        public override bool Read() => throw new NotSupportedException();

        public override bool NextResult() => false;

        public override void Close() => inner.Close();

        public override DataTable GetSchemaTable() => throw new NotSupportedException();

        public override System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();

        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();

        public override byte GetByte(int ordinal) => throw new NotSupportedException();

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override char GetChar(int ordinal) => throw new NotSupportedException();

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();

        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();

        public override double GetDouble(int ordinal) => throw new NotSupportedException();

        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);

        public override float GetFloat(int ordinal) => throw new NotSupportedException();

        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();

        public override short GetInt16(int ordinal) => throw new NotSupportedException();

        public override int GetInt32(int ordinal) => throw new NotSupportedException();

        public override long GetInt64(int ordinal) => throw new NotSupportedException();

        public override int GetOrdinal(string name) => inner.GetOrdinal(name);

        public override string GetString(int ordinal) => throw new NotSupportedException();

        public override int GetValues(object[] values) => throw new NotSupportedException();

        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
    }
}

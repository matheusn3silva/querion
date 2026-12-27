using System;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Tests.Execution;
using Querion.UI;

namespace Querion.SqlServer.Tests;

/// <summary>Telas com um banco de mentira. Rodam em qualquer Windows.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ScreenTests
{
    private readonly FakeDatabase database = new();

    [TestMethod]
    public void Aviso_de_certificado_tem_Cancelar_como_padrao()
    {
        using var server = new FakeSqlServer();
        ScreenTest.Run(new SqlServerProvider(), async screen =>
        {
            await screen.CaptureAsync("1-conexao");
            Assert.IsFalse(screen.Find<TextBox>("Mensagem original").Visible);
            screen.Find<TextBox>("Servidor").Text = server.Address;
            screen.Find<ComboBox>("Autenticação").SelectedIndex = 1;
            screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
            screen.Find<TextBox>("Senha").Text = "senha-de-teste";
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Button("Conectar mesmo assim").Visible);
            await screen.CaptureAsync("2-aviso-de-certificado");

            Assert.AreSame(screen.Button("Cancelar"), screen.Focused);
            Assert.AreEqual(0, server.Logins);

            screen.Button("Cancelar").PerformClick();
            Assert.IsTrue(screen.Button("Conectar").Visible);
            Assert.IsFalse(screen.HasQuery);
            Assert.AreEqual(0, server.Logins);
        });
    }

    [TestMethod]
    public void Mostra_o_resultado_com_NULL_diferente_de_vazio()
    {
        database.Execute = (_, _) => Task.FromResult(CreateOrders(50));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT TOP 50 *\r\nFROM Pedidos\r\nWHERE Status = 'ABERTO'");
            await screen.CaptureAsync("3-resultado");

            var grid = screen.Find<ResultGrid>("Resultado");
            Assert.AreEqual(50, grid.RowCount);
            Assert.AreEqual("NULL", grid[4, 0].FormattedValue);
            Assert.AreEqual("", grid[4, 1].FormattedValue);
            StringAssert.Contains(screen.StatusText(), "servidor-exemplo");
            StringAssert.Contains(screen.StatusText(), "50 linhas");
        });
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

            Assert.AreEqual(1000, screen.Find<ResultGrid>("Resultado").RowCount);
            Assert.IsTrue(screen.Item($"Mostrando as primeiras {1000.ToString("N0", CultureInfo.CurrentCulture)} linhas").Visible);
        });
    }

    [TestMethod]
    public void Bloqueia_alteracao_e_explica()
    {
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            await screen.ExecuteAsync("SELECT 1\r\nDELETE FROM Pedidos");
            await screen.CaptureAsync("5-comando-bloqueado");

            StringAssert.Contains(screen.Find<TextBox>("Mensagens").Text, "linha 2: DELETE");
            Assert.IsEmpty(database.Sent);
        });
    }

    [TestMethod]
    public void A_tela_responde_e_mostra_as_primeiras_linhas_durante_a_consulta()
    {
        database.Execute = (_, token) => Task.FromResult<DbDataReader>(new SlowReader(CreateOrders(3), token));
        ScreenTest.Run(database, async screen =>
        {
            await screen.ConnectAsync("servidor-exemplo");
            screen.Find<SqlEditor>("Comando SQL").Text = "SELECT * FROM Pedidos";
            screen.Item("▶ Executar").PerformClick();

            var grid = screen.Find<ResultGrid>("Resultado");
            await ScreenTest.WaitAsync(() => grid.RowCount == 3);
            Assert.IsTrue(screen.Item("■ Parar").Enabled);
            await screen.CaptureAsync("6-executando");

            screen.Item("■ Parar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Item("▶ Executar").Enabled, seconds: 2);
            StringAssert.Contains(screen.Find<TextBox>("Mensagens").Text, "Consulta cancelada");
        });
    }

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

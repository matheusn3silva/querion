using System;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Drivers;
using Querion.Tests.Screens;

namespace Querion.Oracle.Tests.Screens;

/// <summary>O que muda nas telas da versão para Oracle. O que é igual já é testado na do SQL Server.</summary>
[TestClass]
[DoNotParallelize]
public sealed class OracleScreenTests
{
    private const string Table = "querion_tela";

    /// <summary>Roda o mesmo teste em 100% e em 150%, com uma captura de cada.</summary>
    private static readonly float[] Zooms = [1F, 1.5F];

    [TestInitialize]
    public void Exige_o_servidor() => TestServer.Require();

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    [TestMethod]
    public void Conexao_sem_servico_e_sem_criptografia()
    {
        Network.TrustsThisComputer = false;
        var separator = TestServer.Address.IndexOf('/');
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(new OracleProvider(), async screen =>
            {
                await screen.CaptureAsync(Name("ora-1-conexao", zoom));
                Assert.IsFalse(screen.Has<RadioButton>(), "Só existe um tipo de login.");
                screen.Find<TextBox>("Servidor").Text = TestServer.Address.Substring(0, separator);
                screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
                screen.Find<TextBox>("Senha").Text = "senha-de-teste";
                screen.Button("Conectar").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Button("Conectar").Visible);
                await screen.CaptureAsync(Name("ora-2-sem-servico", zoom));
                Assert.IsFalse(screen.Find<TextBox>("Mensagem original").Visible, "O aviso é do programa, e não do Oracle.");
                Assert.IsFalse(screen.HasQuery);

                screen.Find<TextBox>("Serviço").Text = TestServer.Address.Substring(separator + 1);
                screen.Button("Conectar").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Notice.Visible);
                await screen.CaptureAsync(Name("ora-3-sem-criptografia", zoom));
                Assert.AreSame<object>(screen.Tab.Connection!.EnterButton, screen.Focused);
                Assert.AreSame<object>(screen.Tab.Connection.EnterButton, screen.Tab.Connection.EscapeButton);

                screen.Tab.Connection.EnterButton!.PerformClick();
                Assert.IsFalse(screen.Notice.Visible);
                Assert.IsFalse(screen.HasQuery);
            }, zoom);
        }
    }

    [TestMethod]
    public void Consulta_altera_confere_e_grava()
    {
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(new OracleProvider(), async screen =>
            {
                TestServer.Drop("TABLE " + Table);
                TestServer.Execute(
                    $"CREATE TABLE {Table} (id NUMBER PRIMARY KEY, cliente VARCHAR2(40), valor NUMBER(12, 2), pago CHAR(1), criado DATE)",
                    $"""
                    INSERT INTO {Table}
                    SELECT LEVEL, 'Cliente ' || LEVEL, LEVEL * 1234.5, CASE WHEN MOD(LEVEL, 3) = 0 THEN 'S' ELSE 'N' END, DATE '2026-12-27' + LEVEL
                    FROM dual CONNECT BY LEVEL <= 12
                    """,
                    $"CREATE OR REPLACE PROCEDURE querion_fecha_mes IS BEGIN UPDATE {Table} SET pago = 'S'; END;");
                TestServer.WaitUntilReadable(Table);
                await screen.ConnectAsync(TestServer.Address, TestServer.User, TestServer.Password);
                await screen.ExecuteAsync($"-- Pedidos de um cliente\r\nSELECT id, cliente, valor, pago, criado, NULL AS nota\r\nFROM {Table}\r\nWHERE cliente LIKE q'[Cliente%]'\r\nORDER BY id;");
                await screen.CaptureAsync(Name("ora-4-resultado", zoom));
                Assert.AreEqual(12, screen.Grid.RowCount, screen.Messages.Body);
                Assert.AreEqual("NULL", screen.Grid[5, 0].FormattedValue);
                Assert.AreEqual("SYSTEM", screen.Find<ComboBox>("Esquema").Text);

                await screen.ExecuteAsync($"SELECT id,\r\n  nome_errado\r\nFROM {Table}");
                await screen.CaptureAsync(Name("ora-5-erro", zoom));
                Assert.AreEqual("A coluna “NOME_ERRADO” não existe", screen.Messages.Title);

                await screen.ExecuteAsync("TRUNCATE TABLE " + Table);
                await screen.CaptureAsync(Name("ora-6-bloqueado", zoom));
                Assert.AreEqual("TRUNCATE TABLE está bloqueado no Querion", screen.Messages.Title);

                await screen.ExecuteAsync($"UPDATE {Table} SET pago = 'S' WHERE id <= 12");
                await screen.CaptureAsync(Name("ora-7-confirmar", zoom));
                Assert.AreEqual($"12 linhas serão alteradas em SYSTEM ({TestServer.Address})", screen.Band.Title);
                await screen.ExecuteAsync($"SELECT COUNT(*) FROM {Table} WHERE pago = 'S'");
                Assert.AreEqual("12", screen.Grid[0, 0].FormattedValue);
                Assert.AreEqual("4", CountPaid());
                screen.Button("Confirmar 12 linhas").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
                Assert.AreEqual("12", CountPaid());

                screen.Editor.Text = $"DELETE FROM {Table}";
                screen.Post(() => screen.Button("Executar").PerformClick());
                await screen.AnswerAsync("Voltar ao editor", Name("ora-8-delete-sem-where", zoom));

                screen.Editor.Text = "BEGIN\r\n  querion_fecha_mes;\r\nEND;";
                screen.Post(() => screen.Button("Executar").PerformClick());
                await screen.AnswerAsync("Voltar ao editor", Name("ora-9-bloco", zoom));
                Assert.AreEqual("12", CountPaid());
            }, zoom);
        }
    }

    private static string? CountPaid() => TestServer.Read($"SELECT COUNT(*) FROM {Table} WHERE pago = 'S'");

    private static string Name(string name, float zoom) => zoom == 1 ? name : $"{name}-{zoom * 100:0}";
}

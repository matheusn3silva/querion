using System;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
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

                screen.Editor.Text = "TRUNCATE TABLE " + Table;
                screen.Post(() => screen.Button("Executar").PerformClick());
                await ScreenTest.WaitAsync(() => ScreenTest.Dialog is { Visible: true });
                Assert.IsFalse(ScreenTest.FindIn<Button>(ScreenTest.Dialog!, "Executar sem poder desfazer").Enabled);
                await screen.AnswerAsync("Voltar ao editor", Name("ora-6-sem-volta", zoom));
                await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);
                Assert.AreEqual("4", CountPaid());

                await screen.ExecuteAndAnswerAsync(
                    $"CREATE OR REPLACE PROCEDURE querion_com_erro IS\r\nBEGIN\r\n  UPDATE {Table} SET nome_errado = 1;\r\nEND;\r\n/", "Executar sem poder desfazer");
                await screen.CaptureAsync(Name("ora-10-codigo-com-erro", zoom));
                Assert.AreEqual("O código de QUERION_COM_ERRO tem um erro", screen.Messages.Title);
                Assert.AreEqual(3, screen.Editor.ErrorLine);
                await screen.ExecuteAndAnswerAsync("DROP PROCEDURE querion_com_erro;", "Executar sem poder desfazer");
                Assert.AreEqual("Executado: DROP PROCEDURE querion_com_erro", screen.Messages.Title);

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

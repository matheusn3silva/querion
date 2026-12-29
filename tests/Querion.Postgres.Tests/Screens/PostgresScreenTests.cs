using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Drivers;
using Querion.Postgres.Protocol;
using Querion.Tests.Screens;

namespace Querion.Postgres.Tests.Screens;

/// <summary>O que muda nas telas da versão para PostgreSQL. O que é igual já é testado na do SQL Server.</summary>
[TestClass]
[DoNotParallelize]
public sealed class PostgresScreenTests
{
    private const string Table = "querion_tela" + TestServer.Suffix;

    /// <summary>Roda o mesmo teste em 100% e em 150%, com uma captura de cada.</summary>
    private static readonly float[] Zooms = [1F, 1.5F];

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    [TestMethod]
    public void Servidor_sem_criptografia_avisa_com_Cancelar_como_padrao()
    {
        Network.TrustsThisComputer = false;
        foreach (var zoom in Zooms)
        {
            using var server = new FakePostgres(hasTls: false);
            ScreenTest.Run(new PostgresProvider(), async screen =>
            {
                await screen.CaptureAsync(Name("pg-1-conexao", zoom));
                Assert.IsFalse(screen.Has<RadioButton>(), "Só existe um tipo de login.");
                screen.Find<TextBox>("Servidor").Text = server.Address;
                screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
                screen.Find<TextBox>("Senha").Text = "senha-de-teste";
                screen.Button("Conectar").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Notice.Visible);
                await screen.CaptureAsync(Name("pg-2-sem-criptografia", zoom));
                Assert.AreSame<object>(screen.Tab.Connection!.EnterButton, screen.Focused);
                Assert.AreSame<object>(screen.Tab.Connection.EnterButton, screen.Tab.Connection.EscapeButton);

                screen.Tab.Connection.EnterButton!.PerformClick();
                Assert.IsFalse(screen.Notice.Visible);
                Assert.IsFalse(screen.HasQuery);
                Assert.IsEmpty(server.Received);
            }, zoom);
        }
    }

    [TestMethod]
    public void Consulta_altera_confere_e_grava()
    {
        TestServer.Require();
        foreach (var zoom in Zooms)
        {
            ScreenTest.Run(new PostgresProvider(), async screen =>
            {
                await TestServer.ExecuteAsync($"""
                    DROP TABLE IF EXISTS {Table} CASCADE;
                    CREATE TABLE {Table} (id int PRIMARY KEY, cliente text, valor numeric(12, 2), pago boolean, criado timestamptz);
                    INSERT INTO {Table}
                        SELECT n, 'Cliente ' || n, n * 1234.5, n % 3 = 0, timestamptz '2026-12-27 10:42:20-03' + n * interval '1 day' FROM generate_series(1, 12) n;
                    CREATE OR REPLACE FUNCTION fecha_mes{TestServer.Suffix}() RETURNS int LANGUAGE plpgsql AS
                        $$ BEGIN UPDATE {Table} SET pago = true; RETURN 12; END $$;
                    """);
                await screen.ConnectAsync(TestServer.Address, TestServer.User, TestServer.Password);
                await screen.ExecuteAsync($"-- Pedidos de um cliente\r\nSELECT id, cliente, valor, pago, criado, NULL AS nota\r\nFROM {Table}\r\nWHERE cliente ILIKE $$cliente%$$\r\nORDER BY id;");
                await screen.CaptureAsync(Name("pg-3-resultado", zoom));
                Assert.AreEqual(12, screen.Grid.RowCount, screen.Messages.Body);
                Assert.AreEqual("NULL", screen.Grid[5, 0].FormattedValue);
                Assert.AreEqual("postgres", screen.Find<ComboBox>("Banco").Text);

                await screen.ExecuteAsync($"SELECT id,\r\n  nome_errado\r\nFROM {Table}");
                await screen.CaptureAsync(Name("pg-4-erro", zoom));
                Assert.AreEqual("A coluna “nome_errado” não existe", screen.Messages.Title);

                // Com 150%, a tela do GitHub Actions encolhe a janela, e o texto pode não caber.
                if (zoom == 1) Assert.IsFalse(screen.Messages.HasScrollBar);

                await screen.ExecuteAsync($"SELECT fecha_mes{TestServer.Suffix}()");
                await screen.CaptureAsync(Name("pg-5-select-que-altera", zoom));
                Assert.AreEqual("Esta consulta altera dados", screen.Messages.Title);
                StringAssert.Contains(screen.Messages.Body, "\r\nPL/pgSQL function");
                Assert.IsFalse(screen.Band.Visible);

                screen.Button("Executar com confirmação").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Band.Visible);
                await screen.CaptureAsync(Name("pg-6-select-com-confirmacao", zoom));
                Assert.IsFalse(screen.Button("Executar com confirmação").Visible);
                screen.Button("Desfazer").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
                Assert.AreEqual("4", await CountPaidAsync());

                await screen.ExecuteAsync($"UPDATE {Table} SET pago = true WHERE id <= 12");
                await screen.CaptureAsync(Name("pg-7-confirmar", zoom));
                Assert.AreEqual($"12 linhas serão alteradas em postgres ({TestServer.Address})", screen.Band.Title);
                await screen.ExecuteAsync($"SELECT COUNT(*) FROM {Table} WHERE pago");
                Assert.AreEqual("12", screen.Grid[0, 0].FormattedValue);
                Assert.AreEqual("4", await CountPaidAsync());
                screen.Button("Confirmar 12 linhas").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
                Assert.AreEqual("12", await CountPaidAsync());

                screen.Editor.Text = $"DELETE FROM {Table}";
                screen.Post(() => screen.Button("Executar").PerformClick());
                await screen.AnswerAsync("Voltar ao editor", Name("pg-8-delete-sem-where", zoom));
                Assert.AreEqual("12", await CountPaidAsync());
                await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled);

                await screen.ExecuteAsync(
                    $"CREATE OR REPLACE FUNCTION fecha_mes{TestServer.Suffix}() RETURNS int\r\nLANGUAGE plpgsql\r\nAS $$\r\nBEGIN\r\n  UPDATE {Table} SET pago = false;\r\n  RETURN 1;\r\nEND;\r\n$$;");
                await screen.CaptureAsync(Name("pg-9-function", zoom));
                Assert.AreEqual($"CREATE OR REPLACE FUNCTION fecha_mes{TestServer.Suffix} em postgres ({TestServer.Address})", screen.Band.Title);
                screen.Button("Desfazer").PerformClick();
                await ScreenTest.WaitAsync(() => !screen.Tab.IsPending && screen.Button("Executar").Enabled);
            }, zoom);
        }
    }

    private static Task<string?> CountPaidAsync() => TestServer.ReadAsync($"SELECT COUNT(*) FROM {Table} WHERE pago");

    private static string Name(string name, float zoom) => zoom == 1 ? name : $"{name}-{zoom * 100:0}";
}

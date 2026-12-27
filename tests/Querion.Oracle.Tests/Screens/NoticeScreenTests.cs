using System;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Drivers;
using Querion.Oracle.Protocol;
using Querion.Tests.Screens;

namespace Querion.Oracle.Tests.Screens;

/// <summary>A tela de conexão e os avisos dela, com um servidor falso.</summary>
[TestClass]
[DoNotParallelize]
public sealed class NoticeScreenTests
{
    [TestInitialize]
    public void Vale_como_servidor_da_rede() => Network.TrustsThisComputer = false;

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    [TestMethod]
    [DataRow(1F, "")]
    [DataRow(1.5F, "-150")]
    public void Conexao_sem_servico_sem_criptografia_e_com_certificado_desconhecido(float zoom, string suffix)
    {
        using var open = new FakeOracle { RefusesNegotiation = true };
        using var weak = new FakeOracle { Encryption = OraEncryption.Aes256, Integrity = OraIntegrity.Sha1, HasShortKey = true };
        using var secure = new FakeOracle { HasTls = true };
        ScreenTest.Run(new OracleProvider(), async screen =>
        {
            await screen.CaptureAsync("ora-1-conexao" + suffix);
            Assert.IsFalse(screen.Has<RadioButton>(), "Só existe um tipo de login.");
            var server = screen.Find<TextBox>("Servidor");
            server.Text = $"127.0.0.1:{open.Port}";
            screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
            screen.Find<TextBox>("Senha").Text = "senha-de-teste";
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Button("Conectar").Visible);
            await screen.CaptureAsync("ora-2-sem-servico" + suffix);
            Assert.IsFalse(screen.Find<TextBox>("Mensagem original").Visible, "O aviso é do programa, e não do Oracle.");

            screen.Find<TextBox>("Serviço").Text = "EXEMPLO";
            await RefuseAsync("Esta conexão não usa criptografia", "ora-3-sem-criptografia");

            server.Text = $"127.0.0.1:{weak.Port}";
            await RefuseAsync("A criptografia deste servidor é fraca", "ora-3-criptografia-fraca");

            server.Text = $"tcps://127.0.0.1:{secure.Port}";
            await RefuseAsync("Não foi possível confirmar a identidade deste servidor", "ora-3-certificado");

            async System.Threading.Tasks.Task RefuseAsync(string title, string capture)
            {
                screen.Button("Conectar").PerformClick();
                await ScreenTest.WaitAsync(() => screen.Notice.Visible, seconds: 15);
                await screen.CaptureAsync(capture + suffix);
                Assert.AreEqual(title, screen.Notice.AccessibleName);
                Assert.AreSame<object>(screen.Tab.Connection!.EnterButton, screen.Focused);
                Assert.AreSame<object>(screen.Tab.Connection.EnterButton, screen.Tab.Connection.EscapeButton);
                screen.Tab.Connection.EnterButton!.PerformClick();
                Assert.IsFalse(screen.Notice.Visible);
                Assert.IsFalse(screen.HasQuery);
            }
        }, zoom);
    }

    /// <summary>A barra de rolagem que some no meio da arrumação já deixou o aviso fora do lugar.</summary>
    [TestMethod]
    [DataRow(1F, 1008, 668)]
    [DataRow(1.5F, 672, 445)]
    [DataRow(1.5F, 672, 380)]
    public void O_aviso_fica_alinhado_com_os_campos(float zoom, int width, int height)
    {
        using var open = new FakeOracle { RefusesNegotiation = true };
        ScreenTest.Run(new OracleProvider(), async screen =>
        {
            screen.SetClientSize(width, height);
            var server = screen.Find<TextBox>("Servidor");
            var service = screen.Find<TextBox>("Serviço");
            server.Text = $"127.0.0.1:{open.Port}";
            screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
            screen.Find<TextBox>("Senha").Text = "senha-de-teste";

            // O erro de antes aumenta o conteúdo e pode trazer a barra de rolagem.
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Button("Conectar").Visible);
            service.Text = "EXEMPLO";
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Notice.Visible, seconds: 15);
            Assert.AreEqual(server.Parent!.Left, screen.Notice.Left);
            Assert.IsLessThanOrEqualTo(1, Math.Abs(service.Parent!.Right - screen.Notice.Right));
        }, zoom);
    }
}

using System;
using System.Windows.Forms;
using Microsoft.Win32;
using Querion.Core;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Início comum a todos os executáveis do Querion.</summary>
internal static class Startup
{
    public static void Run(Func<IDatabaseProvider> createProvider)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (!FrameworkRequirement.IsMet(ReadInstalledRelease()))
        {
            MessageBox.Show(
                "Este computador tem uma versão antiga do .NET Framework.\n\n" +
                "O Querion precisa da versão 4.6.2 ou mais nova, que pode ser instalada pelo Windows Update.",
                "Querion",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => MessageBox.Show(
            "Algo inesperado aconteceu. Você pode continuar usando o programa.\n\nDetalhe: " + e.Exception.Message,
            "Querion",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
        var provider = createProvider();
        Application.Run(new MainForm(
            provider,
            new ConnectionStore(JsonFile.PathOf(provider.Product.ConnectionsFile)),
            new DpapiPasswordProtector(),
            new Preferences(JsonFile.PathOf("preferencias.json"))));
    }

    private static int? ReadInstalledRelease()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
        return key?.GetValue("Release") as int?;
    }
}

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Editor simples, sem cores. O definitivo entra na fase 2.</summary>
internal sealed class SqlEditor : TextBox
{
    private const int WmPaste = 0x0302;

    public SqlEditor()
    {
        Multiline = true;
        AcceptsReturn = true;
        AcceptsTab = true;
        WordWrap = false;
        MaxLength = 0;
        HideSelection = false;
        ScrollBars = ScrollBars.Both;
        BorderStyle = BorderStyle.None;
    }

    protected override void WndProc(ref Message m)
    {
        // Texto copiado de outros sistemas quebra linha só com \n, que esta caixa não mostra.
        // O usuário veria em uma linha o que o servidor lê em duas.
        if (m.Msg == WmPaste && TryGetClipboardText() is { } text)
        {
            Paste(Regex.Replace(text, @"\r\n|\r|\n", "\r\n"));
            return;
        }

        base.WndProc(ref m);
    }

    private static string? TryGetClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (ExternalException)
        {
            // Outro programa está usando a área de transferência.
            return null;
        }
    }
}

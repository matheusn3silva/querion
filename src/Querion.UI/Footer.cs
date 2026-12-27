using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Rodapé inteiro na cor da conexão: o sinal mais forte de em qual cliente você está.</summary>
internal sealed class Footer : Control
{
    private string status = "";

    public Footer()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StatusBar;
        Dock = DockStyle.Bottom;
        Font = Theme.Fonts.Small;
        ForeColor = Color.White;
        Height = Dpi.Px(28);
    }

    /// <summary>Texto da direita: linhas, tempo e situação.</summary>
    public string Status
    {
        get => status;
        set
        {
            if (status == value) return;
            status = value;
            AccessibleDescription = value;
            Invalidate();
        }
    }

    protected override void OnTextChanged(System.EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        var padding = Dpi.Px(12);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var statusWidth = TextRenderer.MeasureText(status, Font).Width;
        TextRenderer.DrawText(e.Graphics, status, Font, new Rectangle(Width - padding - statusWidth, 0, statusWidth, Height), ForeColor, flags | TextFormatFlags.Right);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(padding, 0, Width - statusWidth - (3 * padding), Height), ForeColor, flags);
    }
}

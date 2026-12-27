using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Aviso amarelo com título, explicação e botões.</summary>
internal sealed class NoticePanel : Panel
{
    private readonly Label title = new() { AutoSize = true, Font = Theme.Fonts.Title };
    private readonly Label text = new() { AutoSize = true, Font = Theme.Fonts.Interface };
    private readonly Button[] buttons;

    public NoticePanel(params Button[] buttons)
    {
        this.buttons = buttons;
        BackColor = Theme.Warning;
        ForeColor = Theme.Text;
        DoubleBuffered = true;
        Controls.Add(title);
        Controls.Add(text);
        Controls.AddRange(buttons);
    }

    public string Title => title.Text;

    /// <summary>Troca o conteúdo e ajusta a altura para a largura atual.</summary>
    public void Render(string titleText, string bodyText)
    {
        title.Text = titleText;
        text.Text = bodyText;
        AccessibleName = titleText;
        AccessibleDescription = bodyText;

        var padding = Dpi.Px(20);
        title.MaximumSize = text.MaximumSize = new Size(Width - (2 * padding), 0);
        title.Location = new Point(padding - Dpi.Px(3), padding);
        text.Location = new Point(padding - Dpi.Px(3), title.Bottom + Dpi.Px(8));
        var x = padding;
        foreach (var button in buttons)
        {
            button.Location = new Point(x, text.Bottom + Dpi.Px(14));
            x = button.Right + Dpi.Px(10);
        }

        Height = buttons[0].Bottom + padding;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.WarningBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

internal enum ButtonKind
{
    /// <summary>Contorno cinza.</summary>
    Normal,

    /// <summary>Fundo azul. Em avisos, é sempre o caminho seguro.</summary>
    Primary,

    /// <summary>Contorno e texto vermelhos.</summary>
    Danger,
}

internal sealed class FlatButton : Button
{
    private readonly ButtonKind initialKind;
    private ButtonKind kind;
    private bool isHot;

    public FlatButton(string text, ButtonKind kind = ButtonKind.Normal)
    {
        initialKind = this.kind = kind;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Font = Theme.Fonts.Interface;
        Height = Dpi.Px(30);
        Text = text;
    }

    public ButtonKind Kind
    {
        get => kind;
        set
        {
            if (kind == value) return;
            kind = value;
            Invalidate();
        }
    }

    /// <summary>Volta ao estilo com que foi criado.</summary>
    public void ResetKind() => Kind = initialKind;

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Dpi.Px(22);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        isHot = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        isHot = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var fill = Theme.Surface;
        var border = Theme.FieldBorder;
        var text = Theme.Text;
        if (!Enabled)
        {
            fill = Theme.Background;
            border = Theme.Border;
            text = Theme.DisabledText;
        }
        else if (kind == ButtonKind.Primary)
        {
            fill = border = isHot ? ControlPaint.Dark(Theme.Accent, 0.05F) : Theme.Accent;
            text = Color.White;
        }
        else
        {
            if (kind == ButtonKind.Danger) border = text = Theme.Danger;
            if (isHot) fill = Theme.GridHeader;
        }

        var graphics = e.Graphics;
        graphics.Clear(Parent?.BackColor ?? Theme.Background);
        var bounds = ClientRectangle;
        if (Focused)
        {
            // Anel em volta, para o foco aparecer até no botão azul.
            using var ring = new Pen(Theme.Text, Dpi.Px(2)) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            graphics.DrawRectangle(ring, 0, 0, bounds.Width - 1, bounds.Height - 1);
            bounds.Inflate(-Dpi.Px(3), -Dpi.Px(3));
        }

        using (var brush = new SolidBrush(fill)) graphics.FillRectangle(brush, bounds);
        using (var pen = new Pen(border)) graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
        const TextFormatFlags centered =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, text, centered);
    }
}

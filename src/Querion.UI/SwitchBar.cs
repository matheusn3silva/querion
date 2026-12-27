using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Escolha entre poucas páginas, como Resultado e Mensagens.</summary>
internal sealed class SwitchBar : Control
{
    private readonly string[] items;
    private int selected;

    public SwitchBar(params string[] items)
    {
        this.items = items;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.PageTabList;
        BackColor = Theme.Background;
        Dock = DockStyle.Top;
        Font = Theme.Fonts.Interface;
        Height = Dpi.Px(34);
    }

    public event Action? SelectedChanged;

    public int Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            Invalidate();
            SelectedChanged?.Invoke();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        for (var i = 0; i < items.Length; i++)
        {
            if (GetBounds(i).Contains(e.Location)) Selected = i;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        using (var line = new Pen(Theme.Border)) e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);
        for (var i = 0; i < items.Length; i++)
        {
            var bounds = GetBounds(i);
            var isSelected = i == selected;
            TextRenderer.DrawText(
                e.Graphics,
                items[i],
                isSelected ? Theme.Fonts.Bold : Font,
                bounds,
                isSelected ? Theme.Text : Theme.MutedText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (!isSelected) continue;
            using var accent = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(accent, bounds.X, Height - Dpi.Px(2), bounds.Width, Dpi.Px(2));
        }
    }

    private Rectangle GetBounds(int index)
    {
        var x = Dpi.Px(4);
        for (var i = 0; ; i++)
        {
            var width = TextRenderer.MeasureText(items[i], Theme.Fonts.Bold).Width + Dpi.Px(20);
            if (i == index) return new Rectangle(x, 0, width, Height);
            x += width;
        }
    }
}

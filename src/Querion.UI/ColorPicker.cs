using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Escolha da cor da conexão, com mouse ou setas.</summary>
internal sealed class ColorPicker : Control
{
    private static readonly ConnectionColor[] Colors = (ConnectionColor[])Enum.GetValues(typeof(ConnectionColor));

    private ConnectionColor selected;

    public ColorPicker()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        AccessibleName = "Cor";
        AccessibleDescription = Theme.NameOf(selected);
        BackColor = Theme.Background;
        Size = new Size(Colors.Length * CellSize, CellSize);
        TabStop = true;
    }

    public ConnectionColor Selected
    {
        get => selected;
        set
        {
            selected = value;
            AccessibleDescription = Theme.NameOf(value);
            Invalidate();
        }
    }

    private static int CellSize => Dpi.Px(36);

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyCode switch { Keys.Left => -1, Keys.Right => 1, _ => 0 };
        if (step != 0) Selected = (ConnectionColor)(((int)selected + step + Colors.Length) % Colors.Length);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var index = e.X / CellSize;
        if (index >= 0 && index < Colors.Length) Selected = Colors[index];
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var dot = Dpi.Px(20);
        var ring = Dpi.Px(26);
        for (var i = 0; i < Colors.Length; i++)
        {
            var center = new Point((i * CellSize) + (CellSize / 2), CellSize / 2);
            var color = Theme.Of(Colors[i]);
            using (var brush = new SolidBrush(color)) e.Graphics.FillEllipse(brush, center.X - (dot / 2), center.Y - (dot / 2), dot, dot);
            if (Colors[i] != selected) continue;
            using var pen = new Pen(Focused ? Theme.Text : color, Dpi.Px(2));
            e.Graphics.DrawEllipse(pen, center.X - (ring / 2), center.Y - (ring / 2), ring, ring);
        }
    }
}

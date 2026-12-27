using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Campo de texto com borda que fica azul quando tem o foco.</summary>
internal sealed class FieldBox : Control
{
    private const int EmSetCueBanner = 0x1501;

    private string hint = "";

    public FieldBox(string name)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Box = new TextBox { AccessibleName = name, BorderStyle = BorderStyle.None, Font = Theme.Fonts.Interface, ForeColor = Theme.Text };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Box.HandleCreated += (_, _) => ApplyHint();
        Controls.Add(Box);
        Height = Dpi.Px(30);
    }

    public TextBox Box { get; }

    /// <summary>Texto cinza que aparece com o campo vazio.</summary>
    public string Hint
    {
        get => hint;
        set
        {
            hint = value;
            ApplyHint();
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Box.BackColor = Enabled ? Theme.Surface : Theme.Background;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var padding = Dpi.Px(10);
        Box.SetBounds(padding, (Height - Box.Height) / 2, Math.Max(0, Width - (2 * padding)), Box.Height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Box.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Box.BackColor);
        using var pen = new Pen(Box.Focused ? Theme.Accent : Theme.FieldBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (Box.Focused) e.Graphics.DrawLine(pen, 0, Height - 2, Width, Height - 2);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr showWhenFocused, string text);

    private void ApplyHint()
    {
        if (Box.IsHandleCreated) SendMessage(Box.Handle, EmSetCueBanner, new IntPtr(1), hint);
    }
}

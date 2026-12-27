using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Traço fino que anda durante a execução. Quem chama decide o ritmo, para não gastar processador à toa.</summary>
internal sealed class ProgressLine : Control
{
    private int position;
    private bool isActive;

    public ProgressLine()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Height = Dpi.Px(3);
    }

    public bool IsActive
    {
        get => isActive;
        set
        {
            if (isActive == value) return;
            isActive = value;
            position = 0;
            Invalidate();
        }
    }

    public void Step()
    {
        position = (position + 4) % 130;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Border);
        if (!isActive) return;
        using var brush = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(brush, (position - 30) * Width / 100, 0, 30 * Width / 100, Height);
    }
}

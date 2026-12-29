using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Lista com um texto à esquerda e outro, em cinza, à direita.</summary>
internal sealed class PairList : ListBox
{
    public PairList()
    {
        BackColor = Theme.Surface;
        BorderStyle = BorderStyle.None;
        DrawMode = DrawMode.OwnerDrawFixed;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        IntegralHeight = false;
        ItemHeight = Dpi.Px(28);
    }

    /// <summary>Texto da esquerda da linha escolhida, ou nulo.</summary>
    public string? Current => SelectedItem is KeyValuePair<string, string> pair ? pair.Key : null;

    public void Render(IEnumerable<KeyValuePair<string, string>> pairs, int selected)
    {
        var top = Items.Count > 0 ? TopIndex : 0;
        BeginUpdate();
        Items.Clear();
        foreach (var pair in pairs) Items.Add(pair);
        if (selected >= 0 && selected < Items.Count) SelectedIndex = selected;
        if (top < Items.Count) TopIndex = top;
        EndUpdate();
    }

    /// <summary>Texto que o leitor de tela lê.</summary>
    protected override void OnFormat(ListControlConvertEventArgs e)
    {
        base.OnFormat(e);
        if (e.ListItem is KeyValuePair<string, string> pair) e.Value = pair.Value.Length > 0 ? $"{pair.Key}, {pair.Value}" : pair.Key;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || Items[e.Index] is not KeyValuePair<string, string> pair) return;
        using (var background = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Theme.Highlight : BackColor))
        {
            e.Graphics.FillRectangle(background, e.Bounds);
        }

        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        var bounds = Rectangle.Inflate(e.Bounds, -Dpi.Px(12), 0);
        if (pair.Value.Length > 0)
        {
            var width = TextRenderer.MeasureText(pair.Value, Font).Width;
            TextRenderer.DrawText(e.Graphics, pair.Value, Font, new Rectangle(bounds.Right - width, bounds.Y, width, bounds.Height), Theme.MutedText, flags);
            bounds.Width -= width + Dpi.Px(8);
        }

        TextRenderer.DrawText(e.Graphics, pair.Key, Font, bounds, ForeColor, flags);
        if ((e.State & DrawItemState.Focus) != 0 && (e.State & DrawItemState.NoFocusRect) == 0) ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
    }
}

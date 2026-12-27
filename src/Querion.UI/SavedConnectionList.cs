using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Querion.Core.Profiles;

namespace Querion.UI;

internal sealed class SavedConnectionList : ListBox
{
    public SavedConnectionList()
    {
        AccessibleName = "Conexões salvas";
        BackColor = Theme.Surface;
        BorderStyle = BorderStyle.None;
        DrawMode = DrawMode.OwnerDrawFixed;
        Font = Theme.Fonts.Interface;
        IntegralHeight = false;
        ItemHeight = Dpi.Px(57);
    }

    public SavedConnection? Current => SelectedItem as SavedConnection;

    public void Render(IReadOnlyList<SavedConnection> connections, string? selectedId)
    {
        BeginUpdate();
        Items.Clear();
        foreach (var connection in connections)
        {
            var index = Items.Add(connection);
            if (connection.Id == selectedId) SelectedIndex = index;
        }

        EndUpdate();
    }

    /// <summary>Texto que o leitor de tela lê.</summary>
    protected override void OnFormat(ListControlConvertEventArgs e)
    {
        base.OnFormat(e);
        if (e.ListItem is SavedConnection connection) e.Value = $"{connection.Name}, {Describe(connection)}";
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || Items[e.Index] is not SavedConnection connection) return;

        var bounds = e.Bounds;
        using (var background = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Theme.Highlight : BackColor))
        {
            e.Graphics.FillRectangle(background, bounds);
        }

        var dot = Dpi.Px(12);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(Theme.Of(connection.Color)))
        {
            e.Graphics.FillEllipse(brush, bounds.X + Dpi.Px(16), bounds.Y + ((bounds.Height - dot) / 2), dot, dot);
        }

        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        var x = bounds.X + Dpi.Px(40);
        var right = bounds.Right - Dpi.Px(16);
        if (connection.ProtectedPassword is not null)
        {
            const string saved = "Senha salva";
            var width = TextRenderer.MeasureText(saved, Theme.Fonts.Small).Width;
            var area = new Rectangle(right - width, bounds.Y, width, bounds.Height);
            TextRenderer.DrawText(e.Graphics, saved, Theme.Fonts.Small, area, Theme.MutedText, flags | TextFormatFlags.VerticalCenter);
            right -= width + Dpi.Px(8);
        }

        var line = new Rectangle(x, bounds.Y + Dpi.Px(10), right - x, Dpi.Px(19));
        TextRenderer.DrawText(e.Graphics, connection.Name, Theme.Fonts.Bold, line, Theme.Text, flags);
        line.Y += Dpi.Px(19);
        TextRenderer.DrawText(e.Graphics, Describe(connection), Font, line, Theme.MutedText, flags);
        if ((e.State & DrawItemState.Focus) != 0 && (e.State & DrawItemState.NoFocusRect) == 0) ControlPaint.DrawFocusRectangle(e.Graphics, bounds);
    }

    private static string Describe(SavedConnection connection) => $"{connection.Server} · {connection.User ?? "Windows"}";
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>O que a faixa mostra de cada aba.</summary>
internal interface ITabInfo
{
    string Title { get; }

    Color TabColor { get; }

    /// <summary>Tem alteração feita e ainda não gravada.</summary>
    bool IsPending { get; }
}

/// <summary>Faixa de abas, com a cor de cada conexão e botão de fechar.</summary>
internal sealed class TabStrip : Control
{
    private const string PendingText = "pendente";
    private const int AddButton = -2;
    private const int ScrollLeft = -3;
    private const int ScrollRight = -4;

    private IReadOnlyList<ITabInfo> tabs = [];
    private int active;
    private int hot = -1;
    private int offset;

    public TabStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleName = "Abas";
        AccessibleRole = AccessibleRole.PageTabList;
        Dock = DockStyle.Top;
        Font = Theme.Fonts.Interface;
        Height = Dpi.Px(36);
    }

    public event Action<int>? Selecting;

    public event Action<int>? Closing;

    public event Action? Adding;

    public void Render(IReadOnlyList<ITabInfo> value, int activeIndex)
    {
        tabs = value;
        active = activeIndex;
        AccessibleDescription = string.Join(", ", tabs.Select((tab, i) => tab.Title + (i == active ? " (atual)" : "")));
        ShowActive();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ShowActive();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var target = HitTest(e.Location, out var isClose);
        switch (target)
        {
            case AddButton when e.Button == MouseButtons.Left:
                Adding?.Invoke();
                break;
            case ScrollLeft:
                ScrollBy(-Dpi.Px(160));
                break;
            case ScrollRight:
                ScrollBy(Dpi.Px(160));
                break;
            case >= 0 when e.Button == MouseButtons.Middle || (isClose && e.Button == MouseButtons.Left):
                Closing?.Invoke(target);
                break;
            case >= 0 when e.Button == MouseButtons.Left:
                Selecting?.Invoke(target);
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHot(HitTest(e.Location, out _));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHot(-1);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-Math.Sign(e.Delta) * Dpi.Px(80));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Theme.TabBar);
        var visible = new Rectangle(0, 0, TabsWidth, Height);
        graphics.SetClip(visible);
        for (var i = 0; i < tabs.Count; i++)
        {
            var bounds = GetBounds(i);
            if (bounds.IntersectsWith(visible)) PaintTab(graphics, tabs[i], bounds, i == active, i == hot);
        }

        graphics.ResetClip();
        PaintSymbol(graphics, "+", AddBounds, hot == AddButton, Theme.Fonts.Heading);
        if (!IsOverflowing) return;
        PaintSymbol(graphics, "‹", ScrollLeftBounds, hot == ScrollLeft, Theme.Fonts.Title);
        PaintSymbol(graphics, "›", ScrollRightBounds, hot == ScrollRight, Theme.Fonts.Title);
    }

    private static int ButtonWidth => Dpi.Px(32);

    private int TotalWidth => tabs.Sum(GetWidth);

    private bool IsOverflowing => TotalWidth + ButtonWidth > Width;

    /// <summary>Espaço das abas, sem os botões da direita.</summary>
    private int TabsWidth => IsOverflowing ? Math.Max(0, Width - (3 * ButtonWidth)) : Width;

    private Rectangle AddBounds => new(IsOverflowing ? TabsWidth : TotalWidth, 0, ButtonWidth, Height);

    private Rectangle ScrollLeftBounds => new(TabsWidth + ButtonWidth, 0, ButtonWidth, Height);

    private Rectangle ScrollRightBounds => new(TabsWidth + (2 * ButtonWidth), 0, ButtonWidth, Height);

    private static void PaintSymbol(Graphics graphics, string symbol, Rectangle bounds, bool isHot, Font font) => TextRenderer.DrawText(
        graphics,
        symbol,
        font,
        bounds,
        isHot ? Theme.Accent : Theme.Text,
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

    private static void PaintTab(Graphics graphics, ITabInfo tab, Rectangle bounds, bool isActive, bool isHot)
    {
        if (isActive || isHot)
        {
            using var background = new SolidBrush(isActive ? Theme.Background : Theme.GridHeader);
            graphics.FillRectangle(background, bounds);
        }

        using (var brush = new SolidBrush(tab.TabColor))
        {
            if (isActive) graphics.FillRectangle(brush, bounds.X, 0, bounds.Width, Dpi.Px(3));
            var dot = Dpi.Px(9);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.FillEllipse(brush, bounds.X + Dpi.Px(12), (bounds.Height - dot) / 2, dot, dot);
            graphics.SmoothingMode = SmoothingMode.None;
        }

        using (var line = new Pen(Theme.FieldBorder)) graphics.DrawLine(line, bounds.Right - 1, 0, bounds.Right - 1, bounds.Height);

        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        var font = isActive ? Theme.Fonts.Bold : Theme.Fonts.Interface;
        var x = bounds.X + Dpi.Px(26);
        TextRenderer.DrawText(graphics, tab.Title, font, new Rectangle(x, 0, bounds.Width, bounds.Height), Theme.Text, flags);
        if (tab.IsPending)
        {
            x += TextRenderer.MeasureText(tab.Title, Theme.Fonts.Bold).Width;
            TextRenderer.DrawText(graphics, PendingText, Theme.Fonts.Small, new Rectangle(x, 0, bounds.Width, bounds.Height), Theme.Danger, flags);
        }

        TextRenderer.DrawText(
            graphics, "×", Theme.Fonts.Title, GetCloseBounds(bounds), Theme.MutedText, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }

    /// <summary>Largura do texto em negrito, para a aba não mudar de tamanho ao ser escolhida.</summary>
    private static int GetWidth(ITabInfo tab)
    {
        var pending = tab.IsPending ? TextRenderer.MeasureText(PendingText, Theme.Fonts.Small).Width : 0;
        return Dpi.Px(26 + 28) + TextRenderer.MeasureText(tab.Title, Theme.Fonts.Bold).Width + pending;
    }

    private static Rectangle GetCloseBounds(Rectangle tab) => new(tab.Right - Dpi.Px(28), 0, Dpi.Px(24), tab.Height);

    private Rectangle GetBounds(int index)
    {
        var x = -offset;
        for (var i = 0; i < index; i++) x += GetWidth(tabs[i]);
        return new Rectangle(x, 0, GetWidth(tabs[index]), Height);
    }

    private int HitTest(Point point, out bool isClose)
    {
        isClose = false;
        if (AddBounds.Contains(point)) return AddButton;
        if (IsOverflowing && ScrollLeftBounds.Contains(point)) return ScrollLeft;
        if (IsOverflowing && ScrollRightBounds.Contains(point)) return ScrollRight;
        if (point.X >= TabsWidth) return -1;
        for (var i = 0; i < tabs.Count; i++)
        {
            var bounds = GetBounds(i);
            if (!bounds.Contains(point)) continue;
            isClose = GetCloseBounds(bounds).Contains(point);
            return i;
        }

        return -1;
    }

    private void SetHot(int value)
    {
        if (hot == value) return;
        hot = value;
        Invalidate();
    }

    private void ScrollBy(int distance)
    {
        offset = Math.Max(0, Math.Min(offset + distance, TotalWidth - TabsWidth));
        if (!IsOverflowing) offset = 0;
        Invalidate();
    }

    private void ShowActive()
    {
        if (tabs.Count == 0) return;
        ScrollBy(0);
        var bounds = GetBounds(active);
        if (bounds.X < 0) ScrollBy(bounds.X);
        else if (bounds.Right > TabsWidth) ScrollBy(bounds.Right - TabsWidth);
    }
}

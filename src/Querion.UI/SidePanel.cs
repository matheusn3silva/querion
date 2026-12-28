using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Painel à esquerda da consulta, com as tabelas da conexão e os scripts salvos. Começa escondido.</summary>
internal sealed class SidePanel : Panel
{
    public const int TablesPage = 0;
    public const int ScriptsPage = 1;

    private readonly SwitchBar pages = new("Tabelas", "Scripts") { AccessibleName = "Painel" };
    private readonly Panel body = new() { BackColor = Theme.Surface, Dock = DockStyle.Fill };
    private readonly Panel trace = new() { Dock = DockStyle.Top, Height = Dpi.Px(3) };
    private readonly ScriptsView scripts;
    private ExplorerView? explorer;

    public SidePanel(ScriptsView scripts)
    {
        this.scripts = scripts;
        BackColor = Theme.Surface;
        Dock = DockStyle.Left;
        Width = Dpi.Px(280);
        body.Controls.Add(scripts);
        Controls.Add(body);
        Controls.Add(pages);
        Controls.Add(trace);
        var close = new FlatButton("×") { AccessibleName = "Fechar o painel", Anchor = AnchorStyles.Top | AnchorStyles.Right, Height = Dpi.Px(24), TabStop = false };
        close.Location = new Point(pages.Width - close.Width - Dpi.Px(8), Dpi.Px(5));
        close.Click += (_, _) => CloseRequested?.Invoke();
        pages.Controls.Add(close);
        pages.SelectedChanged += () =>
        {
            ShowPage();
            PageChanged?.Invoke();
        };
        ShowPage();
    }

    public event Action? PageChanged;

    public event Action? CloseRequested;

    public int Page
    {
        get => pages.Selected;
        set => pages.Selected = value;
    }

    /// <summary>Troca a árvore pela da conexão da aba atual. A cor é a mesma do rodapé dela.</summary>
    public void ShowExplorer(ExplorerView? view, Color color)
    {
        trace.BackColor = color;
        if (ReferenceEquals(explorer, view)) return;
        if (explorer is { IsDisposed: false }) explorer.Visible = false;
        explorer = view;
        if (view is not null && view.Parent != body) body.Controls.Add(view);
        ShowPage();
    }

    public void FocusContent()
    {
        if (Page == ScriptsPage) scripts.FocusList();
        else explorer?.FocusTree();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
    }

    private void ShowPage()
    {
        scripts.Visible = Page == ScriptsPage;
        if (explorer is not null) explorer.Visible = Page == TablesPage;
    }
}

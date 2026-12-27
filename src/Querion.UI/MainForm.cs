using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Profiles;

namespace Querion.UI;

internal sealed class MainForm : Form
{
    /// <summary>Conexão parada por mais tempo que isso é fechada, para não ocupar o servidor.</summary>
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);

    private readonly IDatabaseProvider provider;
    private readonly ConnectionStore store;
    private readonly IPasswordProtector protector;
    private readonly TabStrip strip = new();
    private readonly Panel body = new() { Dock = DockStyle.Fill };
    private readonly List<WorkTab> tabs = [];
    private readonly System.Windows.Forms.Timer idleCheck = new() { Interval = 60_000 };
    private WorkTab active;
    private bool isClosing;

    public MainForm(string productName, IDatabaseProvider provider, ConnectionStore store, IPasswordProtector protector)
    {
        this.provider = provider;
        this.store = store;
        this.protector = protector;

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Background;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        Icon = AppIcon.Load() ?? Icon;
        KeyPreview = true;
        StartPosition = FormStartPosition.CenterScreen;
        Text = productName;

        // Em telas pequenas, como a de um servidor por acesso remoto, a janela não passa da área visível.
        var area = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1120, 700);
        Size = new Size(Math.Min(Dpi.Px(1136), area.Width), Math.Min(Dpi.Px(707), area.Height));
        MinimumSize = new Size(Math.Min(Dpi.Px(640), area.Width), Math.Min(Dpi.Px(420), area.Height));

        strip.Selecting += index => Activate(tabs[index]);
        strip.Closing += async index => await CloseTabAsync(tabs[index]);
        strip.Adding += AddConnectionTab;
        idleCheck.Tick += (_, _) => tabs.ForEach(tab => tab.Query?.Session.CloseIfIdle(IdleLimit));
        idleCheck.Start();

        Controls.Add(body);
        Controls.Add(strip);
        active = CreateTab();
        active.ShowConnection(provider, store, protector);
        Activate(active);
        ResumeLayout(true);
    }

    protected override void OnShown(EventArgs e)
    {
        active.FocusContent();
        base.OnShown(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);

        // Se o Windows está desligando, não há tempo para perguntar: fechar a conexão desfaz.
        if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing || !tabs.Exists(tab => tab.IsPending)) return;

        e.Cancel = true;
        _ = CloseProgramAsync();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.T:
                AddSameConnectionTab();
                return true;
            case Keys.Control | Keys.Shift | Keys.T:
                AddConnectionTab();
                return true;
            case Keys.Control | Keys.W:
            case Keys.Control | Keys.F4:
                _ = CloseTabAsync(active);
                return true;
            case Keys.Control | Keys.Tab:
                ActivateNext(1);
                return true;
            case Keys.Control | Keys.Shift | Keys.Tab:
                ActivateNext(-1);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) idleCheck.Dispose();
        base.Dispose(disposing);
    }

    private WorkTab CreateTab()
    {
        var tab = new WorkTab();
        tab.Changed += OnTabChanged;
        tabs.Add(tab);
        body.Controls.Add(tab);
        return tab;
    }

    private void AddConnectionTab()
    {
        var tab = CreateTab();
        tab.ShowConnection(provider, store, protector);
        Activate(tab);
    }

    private void AddSameConnectionTab()
    {
        if (active.CloneConnection() is not { } connection)
        {
            AddConnectionTab();
            return;
        }

        var tab = CreateTab();
        tab.ShowQuery(connection);
        Activate(tab);
    }

    private void Activate(WorkTab tab)
    {
        var previous = active;
        active = tab;
        tab.Visible = true;
        tab.BringToFront();
        if (previous != tab) previous.Visible = false;
        RefreshTabs();
        if (Visible) tab.FocusContent();
    }

    private void ActivateNext(int step) => Activate(tabs[(tabs.IndexOf(active) + step + tabs.Count) % tabs.Count]);

    /// <summary>Pergunta sobre cada aba com alteração pendente e, se todas se resolverem, fecha o programa.</summary>
    private async Task CloseProgramAsync()
    {
        if (isClosing) return;
        isClosing = true;
        var canClose = true;
        while (canClose && tabs.Find(tab => tab.IsPending) is { } pending)
        {
            Activate(pending);
            canClose = await pending.PrepareToCloseAsync();
        }

        isClosing = false;
        if (canClose && !IsDisposed) Close();
    }

    private async Task CloseTabAsync(WorkTab tab)
    {
        if (isClosing) return;
        isClosing = true;
        if (tab.IsPending) Activate(tab);
        var canClose = await tab.PrepareToCloseAsync();
        isClosing = false;
        if (canClose && !IsDisposed) CloseTab(tab);
    }

    private void CloseTab(WorkTab tab)
    {
        var index = tabs.IndexOf(tab);
        tabs.Remove(tab);

        // A janela nunca fica sem aba: a última dá lugar a uma conexão nova.
        if (tabs.Count == 0) AddConnectionTab();
        else if (tab == active) Activate(tabs[Math.Min(index, tabs.Count - 1)]);

        tab.Dispose();
        RefreshTabs();
    }

    private void OnTabChanged(WorkTab tab)
    {
        tab.Number = FindNumber(tab);
        if (tabs.Contains(tab)) RefreshTabs();
    }

    /// <summary>Menor número livre entre as abas com o mesmo título.</summary>
    private int FindNumber(WorkTab tab)
    {
        if (tab.Query is null) return 1;
        var used = new HashSet<int>(tabs.Where(other => other != tab && other.BaseTitle == tab.BaseTitle).Select(other => other.Number));
        if (tab.Number > 0 && !used.Contains(tab.Number)) return tab.Number;
        var number = 1;
        while (used.Contains(number)) number++;
        return number;
    }

    private void RefreshTabs()
    {
        strip.Render(tabs, tabs.IndexOf(active));
        AcceptButton = active.Connection?.EnterButton;
        CancelButton = active.Connection?.EscapeButton;
    }
}

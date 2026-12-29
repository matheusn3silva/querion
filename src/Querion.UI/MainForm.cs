using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Profiles;

namespace Querion.UI;

internal sealed class MainForm : Form
{
    /// <summary>Conexão parada por mais tempo que isso é fechada, para não ocupar o servidor.</summary>
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);

    private readonly IDatabaseProvider provider;
    private readonly ConnectionStore store;
    private readonly IPasswordProtector protector;
    private readonly Preferences preferences;
    private readonly ShortcutMap shortcuts;
    private readonly ScriptsView scripts;
    private readonly SidePanel side;
    private readonly Splitter splitter = new() { BackColor = Theme.FieldBorder, Dock = DockStyle.Left, Visible = false, Width = Dpi.Px(3) };

    /// <summary>Uma árvore por conexão, a mesma em todas as abas dela.</summary>
    private readonly Dictionary<CatalogSession, ExplorerView> explorers = [];

    private readonly TabStrip strip = new();
    private readonly Panel body = new() { Dock = DockStyle.Fill };
    private readonly List<WorkTab> tabs = [];
    private readonly System.Windows.Forms.Timer idleCheck = new() { Interval = 60_000 };
    private WorkTab active;
    private bool isClosing;

    /// <summary>O usuário quer o painel aberto. Ele só aparece em abas conectadas.</summary>
    private bool wantsSide;

    public MainForm(IDatabaseProvider provider, ConnectionStore store, IPasswordProtector protector, Preferences preferences)
    {
        this.preferences = preferences;
        shortcuts = new ShortcutMap(preferences, provider.Product.Key);
        scripts = new ScriptsView(preferences, shortcuts, provider.Product.Key);
        side = new SidePanel(scripts) { Visible = false };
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
        Text = $"Querion para {provider.Product.Name}";

        // Em telas pequenas, como a de um servidor por acesso remoto, a janela não passa da área visível.
        var area = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1120, 700);
        Size = new Size(Math.Min(Dpi.Px(1136), area.Width), Math.Min(Dpi.Px(707), area.Height));
        MinimumSize = new Size(Math.Min(Dpi.Px(640), area.Width), Math.Min(Dpi.Px(420), area.Height));

        strip.Selecting += index => Activate(tabs[index]);
        strip.Closing += index => CloseTab(tabs[index]);
        strip.Adding += AddConnectionTab;
        idleCheck.Tick += (_, _) =>
        {
            tabs.ForEach(tab => tab.Query?.Session.CloseIfIdle(IdleLimit));
            foreach (var catalog in explorers.Keys) catalog.CloseIfIdle(IdleLimit);
        };
        idleCheck.Start();
        splitter.MinExtra = Dpi.Px(320);
        splitter.MinSize = Dpi.Px(180);
        side.PageChanged += RefreshSide;
        side.CloseRequested += () => ToggleSide(side.Page);
        scripts.OpenRequested += name => _ = OpenScriptAsync(name);
        scripts.InsertRequested += name => _ = InsertScriptAsync(name);
        scripts.SaveRequested += () => _ = SaveScriptAsync(asksName: true);
        scripts.ShortcutsRequested += ConfigureShortcuts;
        scripts.Failed += error => active?.Query?.ShowProblem(error);

        Controls.Add(body);
        Controls.Add(splitter);
        Controls.Add(side);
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
        CloseProgram();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var action = keyData == (Keys.Control | Keys.F4) ? ShortcutMap.CloseTab : shortcuts.Find(keyData);
        return (action is not null && Perform(action)) || base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            idleCheck.Dispose();
            foreach (var catalog in explorers.Keys) catalog.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Faz o que um atalho ou um botão pediu.</summary>
    /// <returns>Falso se a ação não se aplica agora.</returns>
    private bool Perform(string action)
    {
        switch (action)
        {
            case ShortcutMap.SameTab:
                AddSameConnectionTab();
                return true;
            case ShortcutMap.NewTab:
                AddConnectionTab();
                return true;
            case ShortcutMap.CloseTab:
                CloseTab(active);
                return true;
            case ShortcutMap.NextTab:
                ActivateNext(1);
                return true;
            case ShortcutMap.PreviousTab:
                ActivateNext(-1);
                return true;
            case ShortcutMap.Shortcuts:
                ConfigureShortcuts();
                return true;
        }

        if (active.Query is not { } query) return false;
        switch (action)
        {
            case ShortcutMap.Tables:
                ToggleSide(SidePanel.TablesPage);
                return true;
            case ShortcutMap.Scripts:
                ToggleSide(SidePanel.ScriptsPage);
                return true;
            case ShortcutMap.SaveScript:
                _ = SaveScriptAsync(asksName: false);
                return true;
            default:
                if (shortcuts.ScriptOf(action) is not { } script) return query.Perform(action);
                _ = OpenScriptAsync(script);
                return true;
        }
    }

    private async void ConfigureShortcuts()
    {
        await scripts.ReloadAsync();
        if (IsDisposed) return;
        using var dialog = new ShortcutsDialog(shortcuts, scripts.Names);
        dialog.ShowDialog(this);
    }

    private void ToggleSide(int page)
    {
        wantsSide = !side.Visible || side.Page != page;
        if (side.Page == page) RefreshSide();
        else side.Page = page;
        if (side.Visible) side.FocusContent();
        else active.FocusContent();
    }

    /// <summary>Mostra o painel com a árvore da conexão da aba atual, criada na primeira vez.</summary>
    private void RefreshSide()
    {
        var isVisible = wantsSide && active.Query is not null;
        if (isVisible && side.Page == SidePanel.TablesPage) side.ShowExplorer(FindExplorer(), active.TabColor);
        else if (isVisible) side.ShowExplorer(null, active.TabColor);
        if (isVisible && side.Page == SidePanel.ScriptsPage) _ = scripts.ReloadAsync();
        if (side.Visible == isVisible) return;
        side.Visible = splitter.Visible = isVisible;
    }

    private ExplorerView FindExplorer()
    {
        var catalog = active.Catalog!;
        if (explorers.TryGetValue(catalog, out var existing)) return existing;

        var session = active.Query!.Session;
        var explorer = new ExplorerView(catalog, session.Databases, session.Database);
        explorer.RowsRequested += item => OpenText(catalog.Catalog.WriteFirstRows(item), null, item.Database, isDisposable: true)?.Perform(ShortcutMap.Run);
        explorer.CodeRequested += (item, code) => OpenText(code, null, item.Database);
        explorer.NameRequested += name => active.Query?.WriteAtCursor(name);
        explorer.Failed += error => active.Query?.ShowProblem(error);
        explorers.Add(catalog, explorer);
        return explorer;
    }

    /// <summary>Põe um texto no editor da aba atual ou, se ela já tem algo, em uma aba nova da mesma conexão.</summary>
    /// <param name="database">Banco em que o texto deve rodar, ou nulo para o da aba.</param>
    private QueryView? OpenText(string text, string? scriptName, string? database, bool isDisposable = false)
    {
        if (active.Query is not { } query) return null;
        if (!query.IsFree || (database is not null && database != query.Session.Database))
        {
            var tab = CreateTab();
            var connection = active.CloneConnection(database)!;
            tab.ShowQuery(connection);
            Activate(tab);
            query = tab.Query!;
        }

        query.ShowScript(text, scriptName, isDisposable);
        return query;
    }

    private async Task OpenScriptAsync(string name)
    {
        if (await ReadScriptAsync(name) is { } text) OpenText(text, name, null);
    }

    private async Task InsertScriptAsync(string name)
    {
        if (await ReadScriptAsync(name) is { } text) active.Query?.WriteAtCursor(text);
    }

    private async Task<string?> ReadScriptAsync(string name)
    {
        var folder = scripts.Folder;
        try
        {
            var text = await Task.Run(() => folder.Read(name));
            return IsDisposed ? null : text;
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed) active.Query?.ShowProblem(ScriptsView.Describe($"Não foi possível abrir o script {name}", reason));
            return null;
        }
    }

    /// <param name="asksName">Pergunta o nome mesmo que o texto tenha vindo de um script salvo.</param>
    private async Task SaveScriptAsync(bool asksName)
    {
        if (active.Query is not { } query) return;
        var folder = scripts.Folder;
        var name = query.ScriptName;
        if (asksName || name is null)
        {
            const string note = "O arquivo .sql fica na pasta dos scripts. O caminho aparece no painel Scripts.";
            name = NameDialog.Ask(this, "Salvar o script", name ?? "", note, "Salvar", ScriptFolder.FindProblem);
            if (name is null) return;
        }

        var text = query.ScriptText;
        try
        {
            var isOther = !string.Equals(name, query.ScriptName, StringComparison.OrdinalIgnoreCase);
            if (isOther && await Task.Run(() => folder.Exists(name)) && !AskToReplace(name)) return;
            await Task.Run(() => folder.Save(name, text));
            if (IsDisposed) return;
            if (!query.IsDisposed) query.MarkSaved(name);
            await scripts.ReloadAsync();
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed) query.ShowProblem(ScriptsView.Describe("Não foi possível salvar o script", reason));
        }
    }

    private bool AskToReplace(string name)
    {
        using var dialog = new WarningDialog(
            "Já existe um script com esse nome",
            $"Salvar agora troca o conteúdo de **{name}** pelo texto desta aba.",
            "",
            new FlatButton("Manter o que existe", ButtonKind.Primary) { DialogResult = DialogResult.Cancel },
            new FlatButton("Trocar") { DialogResult = DialogResult.Yes });
        return dialog.ShowDialog(this) == DialogResult.Yes;
    }

    private WorkTab CreateTab()
    {
        var tab = new WorkTab();
        tab.Changed += OnTabChanged;
        tab.ActionRequested += action => Perform(action);
        tab.StructureChanged += changed =>
        {
            if (changed.Catalog is { } catalog && explorers.TryGetValue(catalog, out var explorer)) explorer.Reload(changed.Query!.Session.Databases);
        };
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
        RefreshSide();
        if (Visible) tab.FocusContent();
    }

    private void ActivateNext(int step) => Activate(tabs[(tabs.IndexOf(active) + step + tabs.Count) % tabs.Count]);

    /// <summary>Pergunta sobre cada aba com alteração pendente e, se todas se resolverem, fecha o programa.</summary>
    private async void CloseProgram()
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

    private async void CloseTab(WorkTab tab)
    {
        if (isClosing) return;
        isClosing = true;
        if (tab.IsPending) Activate(tab);
        var canClose = await tab.PrepareToCloseAsync();
        isClosing = false;
        if (canClose && !IsDisposed) RemoveTab(tab);
    }

    private void RemoveTab(WorkTab tab)
    {
        var index = tabs.IndexOf(tab);
        tabs.Remove(tab);

        // A janela nunca fica sem aba: a última dá lugar a uma conexão nova.
        if (tabs.Count == 0) AddConnectionTab();
        else if (tab == active) Activate(tabs[Math.Min(index, tabs.Count - 1)]);

        var catalog = tab.Catalog;
        tab.Dispose();
        RefreshTabs();
        if (catalog is null || tabs.Exists(other => other.Catalog == catalog)) return;

        // Era a última aba desta conexão.
        catalog.Dispose();
        if (!explorers.TryGetValue(catalog, out var explorer)) return;
        explorers.Remove(catalog);
        explorer.Dispose();
    }

    private void OnTabChanged(WorkTab tab)
    {
        tab.Number = FindNumber(tab);
        if (!tabs.Contains(tab)) return;
        RefreshTabs();
        if (tab == active) RefreshSide();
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

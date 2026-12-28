using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Scripts prontos do usuário. Abrir um script só o escreve no editor: quem executa é o usuário.</summary>
internal sealed class ScriptsView : Panel
{
    private readonly Preferences preferences;
    private readonly ShortcutMap shortcuts;
    private readonly string product;
    private readonly PairList list = new() { AccessibleName = "Scripts salvos", Dock = DockStyle.Fill };
    private readonly RichText message = new() { ForeColor = Theme.MutedText, Location = new Point(Dpi.Px(12), Dpi.Px(54)), Visible = false };
    private readonly Label path = new() { AutoEllipsis = true, ForeColor = Theme.MutedText, UseMnemonic = false };
    private readonly ContextMenuStrip menu = new() { Font = Theme.Fonts.Interface };

    public ScriptsView(Preferences preferences, ShortcutMap shortcuts, string product)
    {
        this.preferences = preferences;
        this.shortcuts = shortcuts;
        this.product = product;
        BackColor = Theme.Surface;
        Dock = DockStyle.Fill;
        Font = Theme.Fonts.Interface;

        var top = new Panel { Dock = DockStyle.Top, Height = Dpi.Px(46) };
        var save = new FlatButton("Salvar o script atual…") { Location = new Point(Dpi.Px(8), Dpi.Px(8)) };
        save.Click += (_, _) => SaveRequested?.Invoke();
        top.Controls.Add(save);

        var bottom = new Panel { BackColor = Theme.Background, Dock = DockStyle.Bottom, Height = Dpi.Px(66) };
        var change = new FlatButton("Trocar a pasta…") { Height = Dpi.Px(26), Location = new Point(Dpi.Px(8), Dpi.Px(32)) };
        change.Click += (_, _) => ChangeFolder();
        var keys = new FlatButton("Atalhos…") { Height = change.Height, Location = new Point(change.Right + Dpi.Px(8), change.Top) };
        keys.Click += (_, _) => ShortcutsRequested?.Invoke();
        path.SetBounds(Dpi.Px(6), Dpi.Px(9), Dpi.Px(200), Dpi.Px(18));
        bottom.Controls.Add(path);
        bottom.Controls.Add(change);
        bottom.Controls.Add(keys);
        bottom.Resize += (_, _) => path.Width = bottom.Width - Dpi.Px(12);

        Controls.Add(message);
        Controls.Add(list);
        Controls.Add(top);
        Controls.Add(bottom);
        message.BringToFront();
        list.DoubleClick += (_, _) => Open();
        list.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && list.IndexFromPoint(e.Location) is >= 0 and var index) list.SelectedIndex = index;
        };
        list.ContextMenuStrip = menu;
        menu.Opening += (_, e) =>
        {
            FillMenu();
            e.Cancel = false;
        };
        Resize += (_, _) => message.FitWidth(Math.Max(1, Width - Dpi.Px(24)));
        shortcuts.Changed += RenderNames;
    }

    public event Action<string>? OpenRequested;

    public event Action<string>? InsertRequested;

    public event Action? SaveRequested;

    public event Action? ShortcutsRequested;

    /// <summary>Algo com os arquivos não deu certo.</summary>
    public event Action<DatabaseError>? Failed;

    public IReadOnlyList<string> Names { get; private set; } = [];

    public ScriptFolder Folder => new(preferences.GetScriptFolder(product));

    public void FocusList() => list.Focus();

    /// <summary>Lê a pasta de novo. Ela pode estar em um pen drive ou na rede, então não prende a tela.</summary>
    public async Task ReloadAsync()
    {
        var folder = Folder;
        path.Text = folder.Path;
        try
        {
            Names = await Task.Run(folder.List);
            message.Text = "Nenhum script salvo ainda.";
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            Names = [];
            message.Text = "Não foi possível ler a pasta: " + reason.Message;
        }

        if (!IsDisposed) RenderNames();
    }

    public static DatabaseError Describe(string title, Exception reason) =>
        new(title, "Confira se a pasta dos scripts está acessível e se você pode gravar nela.", reason.Message);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (FindForm()?.ActiveControl == list)
        {
            switch (keyData)
            {
                case Keys.Enter:
                    Open();
                    return true;
                case Keys.F5:
                    _ = ReloadAsync();
                    return true;
                case Keys.F2:
                    Rename();
                    return true;
                case Keys.Delete:
                    Delete();
                    return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            shortcuts.Changed -= RenderNames;
            menu.Dispose();
        }

        base.Dispose(disposing);
    }

    private void RenderNames()
    {
        var current = list.Current;
        list.Render(
            Names.Select(name => new KeyValuePair<string, string>(name, ShortcutMap.Format(shortcuts.KeysOf(shortcuts.IdOfScript(name))))),
            Math.Max(0, Names.ToList().IndexOf(current ?? "")));
        message.Visible = Names.Count == 0;
        message.FitWidth(Math.Max(1, Width - Dpi.Px(24)));
    }

    private void Open()
    {
        if (list.Current is { } name) OpenRequested?.Invoke(name);
    }

    private void Rename()
    {
        if (list.Current is not { } name) return;
        var folder = Folder;
        var newName = NameDialog.Ask(FindForm()!, "Renomear o script", name, "", "Renomear", ScriptFolder.FindProblem);
        if (newName is null || newName == name) return;
        Change("Não foi possível renomear o script", () => folder.Rename(name, newName), () => shortcuts.MoveScript(name, newName));
    }

    private void Delete()
    {
        if (list.Current is not { } name) return;
        var folder = Folder;
        using (var dialog = new WarningDialog(
            "Excluir este script?",
            $"O arquivo **{name}.sql** será apagado do computador, e não dá para desfazer.",
            "",
            new FlatButton("Manter", ButtonKind.Primary) { DialogResult = DialogResult.Cancel },
            new FlatButton("Excluir", ButtonKind.Danger) { DialogResult = DialogResult.Yes }))
        {
            if (dialog.ShowDialog(FindForm()) != DialogResult.Yes) return;
        }

        Change("Não foi possível excluir o script", () => folder.Delete(name), () => shortcuts.MoveScript(name, null));
    }

    private async void Change(string problem, Action change, Action then)
    {
        try
        {
            await Task.Run(change);
            then();
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed) Failed?.Invoke(Describe(problem, reason));
        }

        if (!IsDisposed) await ReloadAsync();
    }

    private void ChangeFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Pasta dos scripts salvos", SelectedPath = Folder.Path };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            preferences.SetScriptFolder(product, dialog.SelectedPath);
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            Failed?.Invoke(Describe("Não foi possível trocar a pasta", reason));
        }

        _ = ReloadAsync();
    }

    private void FillMenu()
    {
        menu.Items.Clear();
        var name = list.Current;
        if (name is not null)
        {
            Add("Abrir", "Enter", Open);
            Add("Escrever no cursor", "", () => InsertRequested?.Invoke(name));
            menu.Items.Add(new ToolStripSeparator());
            Add("Renomear…", "F2", Rename);
            Add("Excluir…", "Delete", Delete);
            menu.Items.Add(new ToolStripSeparator());
        }

        Add("Atualizar", "F5", () => _ = ReloadAsync());

        void Add(string text, string shortcut, Action action)
        {
            var entry = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }
}

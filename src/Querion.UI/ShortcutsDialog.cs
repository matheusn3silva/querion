using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Lista do que tem atalho. O usuário escolhe uma linha e aperta a tecla nova.</summary>
internal sealed class ShortcutsDialog : Form
{
    private const string Help = "Escolha uma linha e aperte a tecla nova. **Delete** deixa sem tecla.";

    private readonly ShortcutMap map;
    private readonly Dictionary<ShortcutAction, Keys> chosen;
    private readonly PairList list = new() { AccessibleName = "Atalhos", Dock = DockStyle.Fill };
    private readonly RichText hint = new(Help) { ForeColor = Theme.MutedText };
    private readonly FlatButton save = new("Salvar", ButtonKind.Primary);

    public ShortcutsDialog(ShortcutMap map, IReadOnlyList<string> scripts)
    {
        this.map = map;
        chosen = map.List(scripts).ToDictionary(action => action, action => map.KeysOf(action.Id));

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        ClientSize = new Size(Dpi.Px(500), Dpi.Px(520));
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcon.Load() ?? Icon;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Atalhos";

        var top = new Panel { Dock = DockStyle.Top, Height = Dpi.Px(48) };
        hint.Location = new Point(Dpi.Px(16), Dpi.Px(14));
        top.Controls.Add(hint);

        var restore = new FlatButton("Restaurar padrão");
        var cancel = new FlatButton("Cancelar") { DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => Save();
        restore.Click += (_, _) => Restore();
        var bar = new Panel { BackColor = Theme.Background, Dock = DockStyle.Bottom, Height = Dpi.Px(58) };
        save.Location = new Point(Dpi.Px(16), Dpi.Px(14));
        cancel.Location = new Point(save.Right + Dpi.Px(10), Dpi.Px(14));
        restore.Location = new Point(ClientSize.Width - Dpi.Px(16) - restore.Width, Dpi.Px(14));
        bar.Controls.AddRange([save, cancel, restore]);

        Controls.Add(list);
        Controls.Add(top);
        Controls.Add(bar);
        CancelButton = cancel;
        Render(0);
        ResumeLayout(true);
    }

    protected override void OnShown(EventArgs e)
    {
        list.Focus();
        base.OnShown(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ActiveControl != list || list.SelectedIndex < 0) return base.ProcessCmdKey(ref msg, keyData);

        var code = keyData & Keys.KeyCode;
        if (keyData is Keys.Delete or Keys.Back)
        {
            Choose(Keys.None);
            return true;
        }

        // Só o modificador ainda não é uma tecla. As setas e o Tab andam pela janela, e o Esc a fecha.
        var isPlain = (keyData & (Keys.Control | Keys.Alt)) == 0 && code is not (>= Keys.F1 and <= Keys.F24);
        if (isPlain || code is Keys.ControlKey or Keys.Menu or Keys.ShiftKey || keyData == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref msg, keyData);
        Choose(keyData);
        return true;
    }

    private void Choose(Keys keys)
    {
        var action = chosen.Keys.ElementAt(list.SelectedIndex);
        if (keys != Keys.None)
        {
            var owner = chosen.FirstOrDefault(pair => pair.Value == keys && pair.Key != action).Key;
            var problem = ShortcutMap.FindProblem(action, keys)
                ?? (owner is null ? null : $"{ShortcutMap.Format(keys)} já é de “{owner.Title}”.");
            if (problem is not null)
            {
                Explain(problem, isProblem: true);
                return;
            }
        }

        chosen[action] = keys;
        Explain(Help, isProblem: false);
        Render(list.SelectedIndex);
    }

    private void Restore()
    {
        foreach (var action in chosen.Keys.ToList()) chosen[action] = action.Standard;
        Explain(Help, isProblem: false);
        Render(Math.Max(0, list.SelectedIndex));
        list.Focus();
    }

    private void Save()
    {
        try
        {
            map.Save(chosen);
            DialogResult = DialogResult.OK;
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            Explain("Não foi possível gravar: " + reason.Message, isProblem: true);
        }
    }

    private void Explain(string text, bool isProblem)
    {
        hint.ForeColor = isProblem ? Theme.Danger : Theme.MutedText;
        hint.Text = text;
        hint.FitWidth(ClientSize.Width - Dpi.Px(32));
        hint.Top = (Dpi.Px(48) - hint.Height) / 2;
    }

    private void Render(int selected) =>
        list.Render(chosen.Select(pair => new KeyValuePair<string, string>(pair.Key.Title, ShortcutMap.Format(pair.Value))), selected);
}

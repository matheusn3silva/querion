using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Pede um nome. O botão só funciona quando o nome serve.</summary>
internal sealed class NameDialog : Form
{
    private readonly FieldBox field;
    private readonly RichText hint = new() { ForeColor = Theme.MutedText };
    private readonly FlatButton accept;
    private readonly Func<string, string?> findProblem;
    private readonly string note;

    private NameDialog(string title, string name, string note, string action, Func<string, string?> findProblem)
    {
        this.findProblem = findProblem;
        this.note = note;
        accept = new FlatButton(action, ButtonKind.Primary) { DialogResult = DialogResult.OK };
        field = new FieldBox("Nome");

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        ClientSize = new Size(Dpi.Px(440), Dpi.Px(176));
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcon.Load() ?? Icon;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = title;

        var padding = Dpi.Px(24);
        field.SetBounds(padding, Dpi.Px(20), ClientSize.Width - (2 * padding), Dpi.Px(30));
        field.Box.Text = name;
        field.Box.TextChanged += (_, _) => Check(field.Box.Text.Trim().Length > 0);
        hint.Location = new Point(padding, field.Bottom + Dpi.Px(10));

        var cancel = new FlatButton("Cancelar") { DialogResult = DialogResult.Cancel };
        var bar = new Panel { BackColor = Theme.Background, Dock = DockStyle.Bottom, Height = Dpi.Px(58) };
        accept.Location = new Point(padding, Dpi.Px(14));
        cancel.Location = new Point(accept.Right + Dpi.Px(10), Dpi.Px(14));
        bar.Controls.Add(accept);
        bar.Controls.Add(cancel);
        Controls.Add(field);
        Controls.Add(hint);
        Controls.Add(bar);
        AcceptButton = accept;
        CancelButton = cancel;
        Check(explains: false);
        ResumeLayout(true);
    }

    /// <returns>O nome, ou nulo se o usuário desistiu.</returns>
    public static string? Ask(IWin32Window owner, string title, string name, string note, string action, Func<string, string?> findProblem)
    {
        using var dialog = new NameDialog(title, name, note, action, findProblem);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.field.Box.Text : null;
    }

    protected override void OnShown(EventArgs e)
    {
        field.Box.Focus();
        field.Box.SelectAll();
        base.OnShown(e);
    }

    private void Check(bool explains)
    {
        var problem = findProblem(field.Box.Text);
        accept.Enabled = problem is null;
        hint.ForeColor = problem is not null && explains ? Theme.Danger : Theme.MutedText;
        hint.Text = problem is not null && explains ? problem : note;
        hint.FitWidth(field.Width);
    }
}

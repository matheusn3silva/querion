using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>
/// Pergunta antes de algo arriscado. Enter e Esc levam ao caminho seguro, que já vem com o foco. Fechar no X
/// é desistir. No que não tem volta, o foco vai para o campo em que o usuário escreve o nome do que será apagado.
/// </summary>
internal sealed class WarningDialog : Form
{
    private readonly FlatButton safe;
    private readonly FieldBox? field;

    /// <param name="back">Botão opcional, à direita, para desistir.</param>
    /// <param name="wordToType">O botão arriscado só funciona depois que o usuário escrever isto, ou nulo.</param>
    public WarningDialog(
        string title, string body, string note, FlatButton safe, FlatButton risky, FlatButton? back = null, string? wordToType = null)
    {
        this.safe = safe;
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcon.Load() ?? Icon;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Querion";

        var padding = Dpi.Px(24);
        var width = Dpi.Px(500);
        Title = title;
        Body = body;
        var y = padding - Dpi.Px(4);
        var heading = new Label
        {
            AutoSize = true,
            Font = Theme.Fonts.Title,
            Location = new Point(padding - Dpi.Px(3), y),
            MaximumSize = new Size(width - (2 * padding), 0),
            Text = title,
            UseMnemonic = false,
        };
        Controls.Add(heading);
        y += heading.PreferredHeight + Dpi.Px(10);
        AddText(body, Theme.Text);
        if (note.Length > 0) AddText(note, Theme.MutedText);
        if (wordToType is not null)
        {
            AddText($"Para continuar, escreva **{wordToType}**", Theme.Text);
            field = new FieldBox("Confirmação por escrito");
            field.SetBounds(padding, y, width - (2 * padding), Dpi.Px(30));
            field.Box.TextChanged += (_, _) =>
            {
                risky.Enabled = string.Equals(field.Box.Text.Trim(), wordToType, StringComparison.OrdinalIgnoreCase);
                AcceptButton = risky.Enabled ? risky : safe;
            };
            Controls.Add(field);
            risky.Enabled = false;
            y = field.Bottom + Dpi.Px(10);
        }

        var bar = new Panel { BackColor = Theme.Background, Bounds = new Rectangle(0, y + Dpi.Px(8), width, Dpi.Px(58)) };
        safe.Location = new Point(padding, Dpi.Px(14));
        risky.Location = new Point(safe.Right + Dpi.Px(10), Dpi.Px(14));
        bar.Controls.Add(safe);
        bar.Controls.Add(risky);
        if (back is not null)
        {
            back.Location = new Point(width - padding - back.Width, Dpi.Px(14));
            back.DialogResult = DialogResult.Cancel;
            bar.Controls.Add(back);
        }

        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };
        Controls.Add(bar);
        ClientSize = new Size(width, bar.Bottom);
        AcceptButton = safe;
        CancelButton = safe;
        ResumeLayout(false);

        void AddText(string text, Color color)
        {
            var paragraph = new RichText(text) { ForeColor = color, Location = new Point(padding, y) };
            paragraph.FitWidth(width - (2 * padding));
            Controls.Add(paragraph);
            y = paragraph.Bottom + Dpi.Px(10);
        }
    }

    public string Title { get; }

    public string Body { get; }

    protected override void OnShown(EventArgs e)
    {
        if (field is null) safe.Focus();
        else field.Box.Focus();
        base.OnShown(e);
    }
}

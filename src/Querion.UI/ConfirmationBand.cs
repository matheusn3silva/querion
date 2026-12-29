using System;
using System.Drawing;
using System.Windows.Forms;
using Querion.Core.Execution;

namespace Querion.UI;

/// <summary>Faixa amarela com o que mudou, a contagem e os botões de desfazer e confirmar.</summary>
internal sealed class ConfirmationBand : Panel
{
    private readonly string connection;
    private readonly RichText title = new() { Font = Theme.Fonts.Interface };
    private readonly RichText countdown = new() { Font = Theme.Fonts.Interface };
    private readonly FlatButton undo = new("Desfazer", ButtonKind.Primary);
    private readonly FlatButton confirm = new("Confirmar");

    /// <param name="connection">Nome da conexão, para não confundir um cliente com outro.</param>
    public ConfirmationBand(string connection)
    {
        this.connection = connection;
        AccessibleName = "Confirmação";
        BackColor = Theme.Warning;
        Dock = DockStyle.Top;
        DoubleBuffered = true;
        Height = Dpi.Px(70);
        ResizeRedraw = true;
        undo.Click += (_, _) => UndoRequested?.Invoke();
        confirm.Click += (_, _) => ConfirmRequested?.Invoke();
        Controls.AddRange([title, countdown, undo, confirm]);
    }

    public event Action? UndoRequested;

    public event Action? ConfirmRequested;

    public string Title => title.PlainText;

    public string Countdown => countdown.PlainText;

    public void Render(PendingChange change, bool isDeciding)
    {
        var rows = change.DescribeRows();
        var place = $"em **{change.Database}** ({connection})";
        title.Text = change.Structure is { } structure
            ? $"**{structure}**{(rows is null ? "" : $", com {rows} {(change.Rows == 1 ? "alterada" : "alteradas")},")} {place}"
            : rows is null
            ? $"Há uma alteração aberta {place}"
            : $"**{char.ToUpper(rows[0])}{rows.Substring(1)}** {(change.Rows == 1 ? "será alterada" : "serão alteradas")} {place}";

        var saved = change.MayHaveSaved ? "Parte pode já ter sido gravada por uma procedure." : "Nada foi gravado ainda.";
        var remaining = (int)Math.Ceiling(change.Remaining.TotalSeconds);
        countdown.Text = isDeciding
            ? "Encerrando a transação…"
            : change.CanConfirm
                ? $"{saved} Desfaz sozinho em **{remaining / 60}:{remaining % 60:00}**."
                : $"O servidor só aceita desfazer. Desfaz sozinho em **{remaining / 60}:{remaining % 60:00}**.";
        confirm.Text = rows is null || change.IsMinimum ? "Confirmar" : $"Confirmar {rows}";
        confirm.Enabled = change.CanConfirm && !isDeciding;
        undo.Enabled = !isDeciding;
        PerformLayout();
    }

    public void FocusSafeButton() => undo.Focus();

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        title.Location = new Point(Dpi.Px(16), Dpi.Px(14));
        countdown.Location = new Point(Dpi.Px(16), Dpi.Px(37));
        confirm.Location = new Point(Width - confirm.Width - Dpi.Px(16), Dpi.Px(20));
        undo.Location = new Point(confirm.Left - undo.Width - Dpi.Px(16), Dpi.Px(20));

        // Em janela estreita, os botões cobrem o texto, e nunca o contrário.
        undo.BringToFront();
        confirm.BringToFront();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.WarningBorder);
        e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

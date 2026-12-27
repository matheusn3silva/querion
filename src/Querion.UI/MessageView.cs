using System;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Página de mensagens: o que houve, o que fazer e o texto original do banco.</summary>
internal sealed class MessageView : Panel
{
    private readonly Label title = new() { AutoSize = true, Font = Theme.Fonts.Title };
    private readonly Label advice = new() { AutoSize = true, Font = Theme.Fonts.Interface };
    private readonly FlatButton goToLine = new("");
    private readonly FlatButton runAsChange = new("Executar com confirmação") { Visible = false };
    private readonly Label caption = new() { AutoSize = true, Font = Theme.Fonts.Interface, ForeColor = Theme.MutedText };
    private readonly TextBox body = new()
    {
        AccessibleName = "Mensagens",
        BackColor = Theme.Surface,
        BorderStyle = BorderStyle.None,
        Font = Theme.Fonts.Editor,
        ForeColor = Theme.MutedText,
        Multiline = true,
        ReadOnly = true,
    };

    private int line;
    private bool hasSeparator;
    private bool hasOffer;

    public MessageView()
    {
        BackColor = Theme.Surface;
        DoubleBuffered = true;
        ForeColor = Theme.Text;
        ResizeRedraw = true;
        goToLine.Click += (_, _) => LineRequested?.Invoke(line);
        runAsChange.Click += (_, _) => ChangeRequested?.Invoke();
        Controls.AddRange([title, advice, runAsChange, goToLine, caption, body]);
        Render("", "", "");
    }

    /// <summary>O usuário quer ver a linha do editor.</summary>
    public event Action<int>? LineRequested;

    /// <summary>O usuário quer executar, com confirmação, a consulta que altera dados.</summary>
    public event Action? ChangeRequested;

    public string Title => title.Text;

    public string Advice => advice.Text;

    public string Body => body.Text;

    public bool HasScrollBar => body.ScrollBars != ScrollBars.None;

    /// <summary>Mostra um problema ou um resumo.</summary>
    /// <param name="text">Texto original do banco ou mensagens da execução.</param>
    /// <param name="errorLine">Linha do editor, ou nulo quando não se sabe.</param>
    /// <param name="offersChange">Mostra o botão que executa de novo, com confirmação.</param>
    public void Render(
        string titleText, string adviceText, string text, bool isProblem = false, int? errorLine = null, string captionText = "", bool offersChange = false)
    {
        if (text.Length == 0) captionText = "";
        hasOffer = offersChange;
        runAsChange.Visible = offersChange;
        title.Text = titleText;
        title.ForeColor = isProblem ? Theme.Danger : Theme.Text;
        title.Visible = titleText.Length > 0;
        advice.Text = adviceText;
        advice.Visible = adviceText.Length > 0;
        line = errorLine ?? 0;
        goToLine.Text = $"Ir para a linha {line}";
        goToLine.Visible = errorLine is not null;
        caption.Text = captionText;
        caption.Visible = captionText.Length > 0;
        hasSeparator = captionText.Length > 0;

        // Os servidores quebram a linha de formas diferentes, e o campo do Windows só entende uma.
        text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        if (body.Text != text) body.Text = text;
        body.Visible = text.Length > 0;
        AccessibleName = $"{titleText}. {adviceText}";
        PerformLayout();
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var left = Dpi.Px(20);
        var width = Math.Max(Dpi.Px(200), Math.Min(Dpi.Px(720), Width - (2 * left)));
        var y = Dpi.Px(18);
        title.MaximumSize = advice.MaximumSize = new Size(width, 0);
        Place(title, Dpi.Px(6), -Dpi.Px(3));
        Place(advice, Dpi.Px(12), -Dpi.Px(3));
        Place(runAsChange, Dpi.Px(10), 0);
        Place(goToLine, Dpi.Px(18), 0);
        if (hasSeparator) y += Dpi.Px(12);
        Place(caption, Dpi.Px(6), -Dpi.Px(3));
        body.SetBounds(left, y, Math.Max(width, Width - left - Dpi.Px(4)), Math.Max(Dpi.Px(20), Height - y - Dpi.Px(6)));

        // A barra de rolagem só aparece quando faz falta. Com a página escondida, o tamanho ainda não vale.
        var needed = TextRenderer.MeasureText(
            body.Text, body.Font, new Size(body.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        body.ScrollBars = needed.Height > body.Height ? ScrollBars.Vertical : ScrollBars.None;

        void Place(Control control, int gap, int offset)
        {
            if (!IsShown(control)) return;
            control.Location = new Point(left + offset, y);
            y = control.Bottom + gap;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!hasSeparator) return;
        using var pen = new Pen(Theme.Border);
        var y = caption.Top - Dpi.Px(12);
        e.Graphics.DrawLine(pen, Dpi.Px(20), y, Math.Min(Dpi.Px(740), Width - Dpi.Px(20)), y);
    }

    /// <summary>Control.Visible diz falso quando a página inteira está escondida; aqui vale só o conteúdo.</summary>
    private bool IsShown(Control control) =>
        control == goToLine ? line > 0 : control == runAsChange ? hasOffer : control.Text.Length > 0;
}

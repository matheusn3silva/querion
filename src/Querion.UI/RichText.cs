using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

/// <summary>Texto com partes em negrito, marcadas com **, que quebra em várias linhas.</summary>
internal sealed class RichText : Control
{
    private readonly List<Word> words = [];
    private Size contentSize;

    public RichText(string text = "")
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.SupportsTransparentBackColor,
            true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
        BackColor = Color.Transparent;
        Font = Theme.Fonts.Interface;
        Text = text;
    }

    /// <summary>Texto sem as marcas de negrito.</summary>
    public string PlainText => Text.Replace("**", "");

    /// <summary>Ajusta o tamanho para o texto caber nesta largura.</summary>
    public void FitWidth(int width)
    {
        Arrange(width);
        Size = contentSize;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = PlainText;
        FitWidth(int.MaxValue);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        foreach (var word in words) TextRenderer.DrawText(e.Graphics, word.Text, word.Font, word.Location, ForeColor, WordFlags);
    }

    private const TextFormatFlags WordFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    /// <summary>
    /// Largura real do texto. A medida do Windows inclui uma folga por chamada, que a subtração elimina.
    /// </summary>
    private static int Measure(string text, Font font) =>
        TextRenderer.MeasureText(text + "|", font, Size.Empty, WordFlags).Width - TextRenderer.MeasureText("|", font, Size.Empty, WordFlags).Width;

    private void Arrange(int width)
    {
        words.Clear();
        var lineHeight = Font.Height + Dpi.Px(2);
        var space = Measure(" ", Font);
        var y = 0;
        var widest = 0;
        var isBold = false;
        foreach (var line in Text.Split('\n'))
        {
            var x = 0;
            foreach (var piece in line.Trim('\r').Split(' '))
            {
                // Uma palavra pode ter um trecho em negrito e outro não, como em "**Vendas**,".
                var parts = piece.Split(["**"], StringSplitOptions.None);
                var wordStart = words.Count;
                var wordWidth = 0;
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) isBold = !isBold;
                    if (parts[i].Length == 0) continue;
                    var font = isBold ? Theme.Fonts.Bold : Font;
                    words.Add(new Word(parts[i], font, new Point(x + wordWidth, y)));
                    wordWidth += Measure(parts[i], font);
                }

                if (x > 0 && x + wordWidth > width)
                {
                    y += lineHeight;
                    for (var i = wordStart; i < words.Count; i++) words[i] = words[i].Move(-x, lineHeight);
                    x = 0;
                }

                x += wordWidth;
                widest = Math.Max(widest, x);
                x += space;
            }

            y += lineHeight;
        }

        contentSize = new Size(widest + 1, y);
    }

    private readonly struct Word(string text, Font font, Point location)
    {
        public string Text { get; } = text;

        public Font Font { get; } = font;

        public Point Location { get; } = location;

        public Word Move(int x, int y) => new(Text, Font, new Point(Location.X + x, Location.Y + y));
    }
}

using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Querion.UI;

/// <summary>
/// Escreve texto de largura fixa direto no GDI. É várias vezes mais rápido que o TextRenderer e põe
/// cada letra exatamente na sua coluna.
/// </summary>
internal sealed class TextCanvas : IDisposable
{
    private const int Opaque = 2;
    private const int Transparent = 1;

    private readonly Graphics graphics;
    private readonly IntPtr canvas;
    private readonly IntPtr previousFont;
    private readonly EditorFont font;
    private int[] widths = [];

    public TextCanvas(Graphics graphics, EditorFont font)
    {
        this.graphics = graphics;
        this.font = font;
        canvas = graphics.GetHdc();
        previousFont = SelectObject(canvas, font.Regular);
        _ = SetBkMode(canvas, Transparent);
    }

    public void Dispose()
    {
        _ = SelectObject(canvas, previousFont);
        graphics.ReleaseHdc(canvas);
    }

    public void Fill(int x, int y, int width, int height, Color color)
    {
        if (width <= 0) return;
        _ = SetBkColor(canvas, ColorTranslator.ToWin32(color));
        var area = new Area { Left = x, Top = y, Right = x + width, Bottom = y + height };
        _ = ExtTextOut(canvas, 0, 0, Opaque, ref area, null, 0, null);
    }

    public void Write(string text, int x, int y, Color color, bool isBold)
    {
        if (text.Length == 0) return;
        if (widths.Length < text.Length)
        {
            widths = new int[Math.Max(text.Length, 256)];
            for (var i = 0; i < widths.Length; i++) widths[i] = font.CharacterWidth;
        }

        _ = SelectObject(canvas, isBold ? font.Bold : font.Regular);
        _ = SetTextColor(canvas, ColorTranslator.ToWin32(color));
        var unused = default(Area);
        _ = ExtTextOut(canvas, x, y, 0, ref unused, text, text.Length, widths);
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr canvas, IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr canvas, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetBkColor(IntPtr canvas, int color);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(IntPtr canvas, int color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtTextOutW")]
    private static extern bool ExtTextOut(IntPtr canvas, int x, int y, int options, ref Area area, string? text, int length, int[]? widths);

    [StructLayout(LayoutKind.Sequential)]
    private struct Area
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

/// <summary>Fontes do editor no formato do GDI e a largura de uma letra.</summary>
internal sealed class EditorFont : IDisposable
{
    public EditorFont(Font regular, Font bold)
    {
        Regular = regular.ToHfont();
        Bold = bold.ToHfont();
        Height = regular.Height;

        const string sample = "MMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMM";
        const System.Windows.Forms.TextFormatFlags flags = System.Windows.Forms.TextFormatFlags.NoPadding;
        var width = System.Windows.Forms.TextRenderer.MeasureText(sample, regular, Size.Empty, flags).Width;
        CharacterWidth = Math.Max(1, (int)Math.Round((double)width / sample.Length));
    }

    public IntPtr Regular { get; }

    public IntPtr Bold { get; }

    public int Height { get; }

    public int CharacterWidth { get; }

    public void Dispose()
    {
        _ = DeleteObject(Regular);
        _ = DeleteObject(Bold);
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr value);
}

using System.Drawing;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Cores e fontes de docs/telas.md.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(0xF7, 0xF8, 0xFA);
    public static readonly Color Surface = Color.White;
    public static readonly Color Text = Color.FromArgb(0x2B, 0x2F, 0x36);
    public static readonly Color MutedText = Color.FromArgb(0x5F, 0x68, 0x75);
    public static readonly Color DisabledText = Color.FromArgb(0x9A, 0xA1, 0xAC);
    public static readonly Color Border = Color.FromArgb(0xE3, 0xE6, 0xEB);
    public static readonly Color FieldBorder = Color.FromArgb(0xC9, 0xCF, 0xD8);
    public static readonly Color Accent = Color.FromArgb(0x3B, 0x6E, 0xA8);
    public static readonly Color Danger = Color.FromArgb(0xB4, 0x48, 0x3F);
    public static readonly Color TabBar = Color.FromArgb(0xE9, 0xEC, 0xF1);
    public static readonly Color GridHeader = Color.FromArgb(0xF1, 0xF3, 0xF6);
    public static readonly Color Highlight = Color.FromArgb(0xE4, 0xEC, 0xF5);
    public static readonly Color Information = Color.FromArgb(0xEC, 0xF1, 0xF8);
    public static readonly Color Warning = Color.FromArgb(0xFF, 0xF3, 0xD9);
    public static readonly Color WarningBorder = Color.FromArgb(0xE2, 0xBE, 0x74);
    public static readonly Color ErrorLine = Color.FromArgb(0xFB, 0xE9, 0xE7);
    public static readonly Color CurrentLine = Color.FromArgb(0xF3, 0xF6, 0xFA);
    public static readonly Color EditorSelection = Color.FromArgb(0xC9, 0xDC, 0xF2);
    public static readonly Color SqlKeyword = Color.FromArgb(0x2C, 0x5C, 0x93);
    public static readonly Color SqlText = Color.FromArgb(0x8F, 0x5B, 0x13);
    public static readonly Color SqlNumber = Color.FromArgb(0x2A, 0x73, 0x54);
    public static readonly Color SqlComment = Color.FromArgb(0x66, 0x70, 0x7D);

    private static FontSet? fonts;

    public static FontSet Fonts => fonts?.Factor == Dpi.Factor ? fonts : fonts = new FontSet(Dpi.Factor);

    public static Color Of(ConnectionColor color) => color switch
    {
        ConnectionColor.Blue => Accent,
        ConnectionColor.Green => Color.FromArgb(0x2E, 0x7D, 0x5B),
        ConnectionColor.Purple => Color.FromArgb(0x7A, 0x5B, 0xA6),
        ConnectionColor.Ochre => Color.FromArgb(0x94, 0x60, 0x10),
        ConnectionColor.Pink => Color.FromArgb(0xA8, 0x4B, 0x7E),
        _ => MutedText,
    };

    public static string NameOf(ConnectionColor color) => color switch
    {
        ConnectionColor.Blue => "Azul",
        ConnectionColor.Green => "Verde",
        ConnectionColor.Purple => "Roxo",
        ConnectionColor.Ochre => "Ocre",
        ConnectionColor.Pink => "Rosa",
        _ => "Cinza",
    };

    /// <summary>Fontes no tamanho do zoom atual. Duram enquanto o programa estiver aberto.</summary>
    internal sealed class FontSet(float factor)
    {
        public float Factor { get; } = factor;

        public Font Interface { get; } = Create("Segoe UI", 13, FontStyle.Regular);

        public Font Bold { get; } = Create("Segoe UI", 13, FontStyle.Bold);

        public Font Italic { get; } = Create("Segoe UI", 13, FontStyle.Italic);

        public Font Small { get; } = Create("Segoe UI", 12, FontStyle.Regular);

        public Font Title { get; } = Create("Segoe UI", 14, FontStyle.Bold);

        public Font Heading { get; } = Create("Segoe UI", 20, FontStyle.Bold);

        public Font Editor { get; } = CreateEditor(FontStyle.Regular);

        public Font EditorBold { get; } = CreateEditor(FontStyle.Bold);

        private static Font Create(string family, int size, FontStyle style) => new(family, Dpi.Px(size), style, GraphicsUnit.Pixel);

        /// <summary>Cascadia Mono vem no Windows 11. Nos outros, Consolas.</summary>
        private static Font CreateEditor(FontStyle style)
        {
            const string preferred = "Cascadia Mono";
            var font = Create(preferred, 14, style);
            if (font.Name == preferred) return font;
            font.Dispose();
            return Create("Consolas", 14, style);
        }
    }
}

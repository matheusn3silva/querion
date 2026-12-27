using System.Drawing;

namespace Querion.UI;

internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(0xF7, 0xF8, 0xFA);
    public static readonly Color Surface = Color.White;
    public static readonly Color Text = Color.FromArgb(0x2B, 0x2F, 0x36);
    public static readonly Color MutedText = Color.FromArgb(0x7A, 0x82, 0x8E);
    public static readonly Color Border = Color.FromArgb(0xE3, 0xE6, 0xEB);
    public static readonly Color Accent = Color.FromArgb(0x3B, 0x6E, 0xA8);
    public static readonly Color Danger = Color.FromArgb(0xB4, 0x48, 0x3F);

    public static Font CreateInterfaceFont() => new("Segoe UI", 9F);

    /// <summary>Cascadia Mono vem no Windows 11. Nos outros, Consolas.</summary>
    public static Font CreateEditorFont()
    {
        const string preferred = "Cascadia Mono";
        var font = new Font(preferred, 10F);
        if (font.Name == preferred) return font;
        font.Dispose();
        return new Font("Consolas", 10.5F);
    }
}

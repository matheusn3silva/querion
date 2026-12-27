using System.Drawing;

namespace Querion.UI;

/// <summary>Ícone das janelas, embutido no próprio executável.</summary>
internal static class AppIcon
{
    /// <summary>Devolve nulo quando o executável não embute o ícone, como nos testes.</summary>
    public static Icon? Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("Querion.ico");
        return stream is null ? null : new Icon(stream);
    }
}

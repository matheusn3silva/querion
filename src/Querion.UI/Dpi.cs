using System;
using System.Drawing;

namespace Querion.UI;

/// <summary>
/// Converte medidas de 100% para o zoom do Windows. O programa calcula tudo aqui, em vez de usar o
/// ajuste automático do Windows Forms, que erra em telas criadas depois da abertura.
/// </summary>
internal static class Dpi
{
    /// <summary>1 em 100%, 1,5 em 150%. Os testes trocam para ver outros zooms.</summary>
    public static float Factor { get; set; } = ReadSystemFactor();

    public static int Px(int value) => (int)Math.Round(value * Factor);

    private static float ReadSystemFactor()
    {
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        return screen.DpiX / 96F;
    }
}

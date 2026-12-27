namespace Querion.Core;

/// <summary>Versão mínima do .NET Framework para o programa funcionar.</summary>
internal static class FrameworkRequirement
{
    /// <summary>Menor valor de "Release" que o Windows grava no registro para a versão 4.6.2.</summary>
    public const int MinimumRelease = 394802;

    /// <param name="installedRelease">Valor lido do registro, ou nulo quando ele não existe.</param>
    public static bool IsMet(int? installedRelease) => installedRelease >= MinimumRelease;
}

using System;
using System.Globalization;

namespace Querion.Core.Drivers;

/// <summary>
/// Número em texto, com todos os dígitos do servidor. Os bancos guardam bem mais do que cabe no decimal do .NET.
/// </summary>
internal sealed class LongNumber(string text) : IFormattable
{
    /// <summary>Só troca o ponto pelo separador decimal do Windows do usuário.</summary>
    public string ToString(string? format, IFormatProvider? provider) =>
        text.Replace(".", NumberFormatInfo.GetInstance(provider).NumberDecimalSeparator);

    public override string ToString() => text;
}

using System;
using System.Globalization;
using System.Text;

namespace Querion.Core.Execution;

/// <summary>Transforma um valor do banco no texto curto que aparece na grade.</summary>
internal static class CellText
{
    private const int MaximumLength = 500;
    private const int MaximumBytes = 32;

    public static string Format(object value, string typeName) => value switch
    {
        string text => Shorten(text),
        bool flag => flag ? "1" : "0",
        byte[] bytes => FormatBytes(bytes),
        DateTime date => FormatDate(date, typeName),
        DateTimeOffset date => date.ToString(DateTimePattern(date.Ticks) + " zzz", CultureInfo.CurrentCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.CurrentCulture),
        _ => Shorten(value.ToString() ?? ""),
    };

    private static string Shorten(string text)
    {
        var length = Math.Min(text.Length, MaximumLength);
        var result = new StringBuilder(length + 1);
        for (var i = 0; i < length; i++)
        {
            // A grade mostra uma linha só por célula.
            result.Append(char.IsControl(text[i]) ? ' ' : text[i]);
        }

        if (text.Length > length) result.Append('…');
        return result.ToString();
    }

    private static string FormatDate(DateTime date, string typeName) =>
        string.Equals(typeName, "date", StringComparison.OrdinalIgnoreCase)
            ? date.ToString("d", CultureInfo.CurrentCulture)
            : date.ToString(DateTimePattern(date.Ticks), CultureInfo.CurrentCulture);

    /// <summary>Data e hora como no Windows do usuário, com os decimais logo depois dos segundos.</summary>
    private static string DateTimePattern(long ticks)
    {
        var culture = CultureInfo.CurrentCulture;
        var pattern = culture.DateTimeFormat.ShortDatePattern + " " + culture.DateTimeFormat.LongTimePattern;
        var fraction = ticks % TimeSpan.TicksPerSecond;
        if (fraction == 0) return pattern;

        var digits = fraction.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
        return pattern.Replace("ss", $"ss'{culture.NumberFormat.NumberDecimalSeparator}{digits}'");
    }

    private static string FormatBytes(byte[] bytes)
    {
        var length = Math.Min(bytes.Length, MaximumBytes);
        var result = new StringBuilder("0x", 2 + (length * 2) + 1);
        for (var i = 0; i < length; i++) result.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        if (bytes.Length > length) result.Append('…');
        return result.ToString();
    }
}
